using System.Diagnostics;
using System.Text.Json;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using Xunit.Abstractions;

namespace AIEngineer.Core.Tests;

public class LineEvaluationTests
{
    private readonly ITestOutputHelper output;

    public LineEvaluationTests(ITestOutputHelper output) => this.output = output;

    private static RouteRequest Request(TrackGraph g, int from, int to) => new RouteRequest
    {
        EndA = new TrackPosition(from, g.Length(from) / 2 - 50),
        OutwardA = TrackDirection.Backward,
        EndB = new TrackPosition(from, g.Length(from) / 2 + 50),
        OutwardB = TrackDirection.Forward,
        TrainLength = 100,
        Goal = new TrackPosition(to, g.Length(to) / 2),
    };

    private static RouteRequest Plain(RouteRequest r)
    {
        r.PassingSidingPenalty = 0;
        r.WrongHandPenalty = 0;
        return r;
    }

    private static HashSet<int> Tracks(Route r) => r.Legs.SelectMany(l => l.Pieces).Select(p => p.Track).ToHashSet();

    /// <summary>Whole sidings run through, and meters run on the left of double track, the goal's and start's own tracks aside.</summary>
    private static (double Sidings, double Left) Count(TrackGraph g, Route r, int from, int to)
    {
        double sidings = 0, left = 0;
        foreach (var piece in r.Legs.SelectMany(l => l.Pieces))
        {
            if (piece.Track == from || piece.Track == to)
                continue;
            var part = Math.Abs(piece.To - piece.From);
            sidings += g.Preference.SidingShare(piece.Track) * part / g.Length(piece.Track);
            if (g.Preference.WrongHand(piece.Track, piece.To >= piece.From ? TrackDirection.Forward : TrackDirection.Backward))
                left += part;
        }
        return (sidings, left);
    }

    [MapExportFact]
    public void RoutesKeepToTheMainLineAndTheRight()
    {
        var (g, names, _) = RealNetworkTests.Load(Environment.GetEnvironmentVariable("AIE_NETWORK_JSON")!);
        var p = g.Preference;
        output.WriteLine($"{Enumerable.Range(0, g.TrackCount).Count(t => p.SidingShare(t) > 0)} tracks of passing sidings; {Enumerable.Range(0, g.TrackCount).Count(p.IsDouble)} of double track");
        foreach (var t in Enumerable.Range(0, g.TrackCount).Where(t => p.IsDouble(t) || (p.SidingShare(t) > 0.15)))
            output.WriteLine($"  {names[t]} {g.Length(t):F0} m: {(p.IsDouble(t) ? "double, right hand " + (p.WrongHand(t, TrackDirection.Forward) ? "backward" : "forward") : $"siding {p.SidingShare(t):F2}")}");
        var ends = Enumerable.Range(0, g.TrackCount).Where(t => g.Length(t) > 120).ToArray();
        var router = new Router(g);
        var random = new Random(327);
        int found = 0, changed = 0, sidingsBefore = 0, sidingsAfter = 0, leftBefore = 0, leftAfter = 0, moreReversals = 0;
        double most = 0, sum = 0;
        var still = new Dictionary<string, int>();
        for (var k = 0; k < 1500; k++)
        {
            int from = ends[random.Next(ends.Length)], to = ends[random.Next(ends.Length)];
            var plain = router.Find(Plain(Request(g, from, to)));
            var kept = router.Find(Request(g, from, to));
            Assert.Equal(plain == null, kept == null);
            if (plain == null || kept == null)
                continue;
            found++;
            var (s0, l0) = Count(g, plain, from, to);
            var (s1, l1) = Count(g, kept, from, to);
            sidingsBefore += s0 > 0.5 ? 1 : 0;
            sidingsAfter += s1 > 0.5 ? 1 : 0;
            leftBefore += l0 > 200 ? 1 : 0;
            leftAfter += l1 > 200 ? 1 : 0;
            if (l1 > 200 || s1 > 0.5)
            {
                foreach (var t in kept.Legs.SelectMany(l => l.Pieces).Where(x => x.Track != from && x.Track != to && (p.SidingShare(x.Track) > 0.3
                             || (g.Length(x.Track) > 200 && p.WrongHand(x.Track, x.To >= x.From ? TrackDirection.Forward : TrackDirection.Backward)))).Select(x => names[x.Track]).Distinct())
                    still[t] = still.GetValueOrDefault(t) + 1;
            }
            if (!Tracks(plain).SetEquals(Tracks(kept)))
            {
                changed++;
                var more = kept.Running - plain.Running;
                sum += more;
                most = Math.Max(most, more);
            }
            if (kept.Reversals > plain.Reversals)
            {
                moreReversals++;
                output.WriteLine($"  a reversal more ({plain.Running:F0} m/{plain.Reversals} to {kept.Running:F0} m/{kept.Reversals}): {names[from]} -> {names[to]}");
            }
        }
        output.WriteLine($"{found} routes, {changed} changed, {(changed > 0 ? sum / changed : 0):F1} m more on average, {most:F0} m at most");
        output.WriteLine($"through a whole passing siding: {sidingsBefore} before, {sidingsAfter} now; over 200 m on the left of double track: {leftBefore} before, {leftAfter} now");
        foreach (var (name, count) in still.OrderByDescending(x => x.Value).Take(15))
            output.WriteLine($"  still {name}: {count}");
        Assert.True(sidingsAfter <= sidingsBefore && leftAfter <= leftBefore);
        // Only near ties: a shorter way with a reversal against a longer one without.
        Assert.True(moreReversals <= found / 100, $"{moreReversals} of {found} routes reverse more");
    }

    /// <summary>The seconds to run each track at its curves' limits, a yard's cap and a road speed, from the export's own line.</summary>
    private static double[] Seconds(TrackGraph g, string path, double roadKmh)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var seconds = new double[g.TrackCount];
        var index = 0;
        foreach (var t in doc.RootElement.GetProperty("tracks").EnumerateArray())
        {
            var points = t.GetProperty("pts").EnumerateArray().Select(x => new MapPoint(x[0].GetDouble(), x[1].GetDouble())).ToArray();
            var offsets = new double[points.Length];
            for (var i = 1; i < points.Length; i++)
                offsets[i] = offsets[i - 1] + points[i].DistanceTo(points[i - 1]);
            var cap = (t.GetProperty("name").GetString() ?? "").StartsWith("[Y]", StringComparison.Ordinal) ? 30 : roadKmh;
            var limits = CurveSpeed.Profile(offsets, points, cap);
            var length = g.Length(index);
            var steps = Math.Max(1, (int)(length / 5));
            for (var i = 0; i < steps; i++)
                seconds[index] += length / steps / (Math.Min(roadKmh / 3.6, limits.LimitAt((i + 0.5) * offsets[^1] / steps)));
            index++;
        }
        return seconds;
    }

    [MapExportFact]
    public void WouldTravelTimeChooseBetterRoutes()
    {
        foreach (var yard in new[] { Router.SidingPenalty, 1000 /* until #329 */ })
        {
            Compare(50, yard);   // The setting's default.
            Compare(80, yard);
        }
    }

    private void Compare(double roadKmh, double yardPenalty)
    {
        output.WriteLine($"== Road speed {roadKmh} km/h, a passed yard's car track {yardPenalty} m");
        var path = Environment.GetEnvironmentVariable("AIE_NETWORK_JSON")!;
        var (g, names, _) = RealNetworkTests.Load(path);
        var seconds = Seconds(g, path, roadKmh);
        // Meters at the road speed, so the price of a track is never under its length and the search stays exact.
        var slower = Enumerable.Range(0, g.TrackCount).Select(t => Math.Max(0, seconds[t] * roadKmh / 3.6 - g.Length(t))).ToArray();
        double Time(Route r) => r.Legs.SelectMany(l => l.Pieces).Sum(x => seconds[x.Track] * Math.Abs(x.To - x.From) / g.Length(x.Track)) + 60 * r.Reversals;
        var ends = Enumerable.Range(0, g.TrackCount).Where(t => g.Length(t) > 120).ToArray();
        var router = new Router(g);
        var random = new Random(42);
        int found = 0, changed = 0, better = 0, worse = 0, moreReversals = 0;
        long tracksA = 0, tracksB = 0;
        Stopwatch watchA = new(), watchB = new();
        double timeA = 0, saved = 0, farther = 0;
        var rows = new List<(double Saved, string Text)>();
        for (var k = 0; k < 1040; k++)
        {
            int from = ends[random.Next(ends.Length)], to = ends[random.Next(ends.Length)];
            long askedA = 0, askedB = 0;
            var a = Request(g, from, to);
            a.SidingPenalty = yardPenalty;
            a.TrackPenalty = _ => { askedA++; return 0; };
            var b = Request(g, from, to);
            b.SidingPenalty = yardPenalty;
            b.TrackPenalty = t => { askedB++; return slower[t]; };
            var warm = k < 40;
            if (!warm) watchA.Start();
            var routeA = router.Find(a);
            watchA.Stop();
            if (!warm) watchB.Start();
            var routeB = router.Find(b);
            watchB.Stop();
            if (warm || routeA == null || routeB == null)
                continue;
            found++;
            tracksA += askedA;
            tracksB += askedB;
            timeA += Time(routeA);
            if (Tracks(routeA).SetEquals(Tracks(routeB)))
                continue;
            changed++;
            var gain = Time(routeA) - Time(routeB);
            saved += gain;
            farther += routeB.Running - routeA.Running;
            better += gain > 10 ? 1 : 0;
            worse += gain < -10 ? 1 : 0;
            moreReversals += routeB.Reversals > routeA.Reversals ? 1 : 0;
            rows.Add((gain, $"{gain,5:F0} s of {Time(routeA):F0}, {routeB.Running - routeA.Running,6:F0} m farther of {routeA.Running:F0}, reversals {routeA.Reversals}->{routeB.Reversals}: {names[from]} -> {names[to]}"));
        }
        output.WriteLine($"{found} routes: {changed} differ with travel time; {better} over 10 s quicker, {worse} over 10 s slower, {moreReversals} with more reversals");
        output.WriteLine($"time saved {saved:F0} s of {timeA:F0} ({100 * saved / timeA:F2}%); changed routes {(changed > 0 ? farther / changed : 0):F0} m farther on average");
        output.WriteLine($"search: {watchA.Elapsed.TotalMilliseconds / found:F2} ms, {tracksA / found} links priced; with time {watchB.Elapsed.TotalMilliseconds / found:F2} ms, {tracksB / found}");
        foreach (var (_, text) in rows.OrderByDescending(r => r.Saved).Take(8).Concat(rows.OrderBy(r => r.Saved).Take(4)))
            output.WriteLine("  " + text);
        Assert.True(found > 300);
    }
}
