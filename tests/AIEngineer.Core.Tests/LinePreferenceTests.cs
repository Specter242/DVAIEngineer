using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class LinePreferenceTests
{
    private const string LoopMain = "[y#]_[doubletrack]_[Main-7-T]", LoopSiding = "[y]_[doubletrack]_[Siding-7-D]";

    private static MapPoint[] Line(double x0, double x1, double z)
    {
        var n = (int)(Math.Abs(x1 - x0) / 5);
        return Enumerable.Range(0, n + 1).Select(i => new MapPoint(x0 + (x1 - x0) * i / n, z)).ToArray();
    }

    private static int Add(TrackGraphBuilder b, string name, double x0, double x1, double z, double? length = null)
    {
        var line = Line(x0, x1, z);
        var t = b.AddTrack(length ?? Math.Abs(x1 - x0), line[0], line[^1]);
        b.SetLine(t, LinePreference.RoleOf(name), line);
        return t;
    }

    /// <summary>West, two tracks side by side (north is branch 0, 4.5 m north of south), east.</summary>
    private static (TrackGraph Graph, int West, int North, int South, int East) Pair(string north, string south, string ends = "Road 1",
        double northLength = 1000, double southLength = 1000, bool northReversed = false)
    {
        var b = new TrackGraphBuilder();
        var west = Add(b, ends, -1000, 0, 0);
        var n = northReversed ? Add(b, north, 1000, 0, 4.5, northLength) : Add(b, north, 0, 1000, 4.5, northLength);
        var s = Add(b, south, 0, 1000, 0, southLength);
        var east = Add(b, ends, 1000, 2000, 0);
        var (w, e) = northReversed ? (TrackEnd.End, TrackEnd.Start) : (TrackEnd.Start, TrackEnd.End);
        b.AddJunction(west, TrackEnd.End, new[] { (n, w), (s, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (n, e), (s, TrackEnd.End) }, new MapPoint(1000, 0));
        return (b.Build(), west, n, s, east);
    }

    private static Route Run(TrackGraph g, int from, int to, bool eastward, Action<RouteRequest>? change = null)
    {
        var request = new RouteRequest
        {
            EndA = new TrackPosition(from, 400),
            OutwardA = TrackDirection.Backward,
            EndB = new TrackPosition(from, 450),
            OutwardB = TrackDirection.Forward,
            TrainLength = 50,
            FirstLeader = eastward ? ConsistEnd.B : ConsistEnd.A,
            Goal = new TrackPosition(to, 500),
        };
        change?.Invoke(request);
        var route = new Router(g).Find(request);
        Assert.NotNull(route);
        return route!;
    }

    private static int[] Tracks(Route r) => r.Legs.SelectMany(l => l.Pieces).Select(p => p.Track).ToArray();

    [Theory]
    [InlineData("[y#]_[doubletrack]_[Main-0-D]", LineRole.LoopMain)]
    [InlineData("[y]_[doubletrack]_[Siding-0-T]", LineRole.LoopSiding)]
    [InlineData("[y]_[doubletrack]_[Siding-DonutHelpers-D] 47", LineRole.LoopSiding)]
    [InlineData("[#] main-a13-2", LineRole.MainLine)]
    [InlineData("main-12", LineRole.MainLine)]
    [InlineData("[#] rr-line-3", LineRole.None)]
    [InlineData("[Y]_[HB]_[A-01-M]", LineRole.None)]
    [InlineData("[#] Road 12", LineRole.None)]
    [InlineData("[#] maintenance-1", LineRole.None)]
    [InlineData(null, LineRole.None)]
    public void ATrackNameGivesItsPartOnTheLine(string? name, LineRole role) => Assert.Equal(role, LinePreference.RoleOf(name!));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALoopsMainTrackIsTakenBothWaysThoughItDivergesAndIsLonger(bool eastward)
    {
        // The siding is the straight leg (branch 0) and 14 m shorter, as at Double Track's loop 1.
        var (g, west, siding, main, east) = Pair(LoopSiding, LoopMain, southLength: 1014);
        var tracks = eastward ? Tracks(Run(g, west, east, true)) : Tracks(Run(g, east, west, false));
        Assert.Contains(main, tracks);
        Assert.DoesNotContain(siding, tracks);
        var plain = eastward ? Run(g, west, east, true, r => r.PassingSidingPenalty = 0) : Run(g, east, west, false, r => r.PassingSidingPenalty = 0);
        Assert.Contains(siding, Tracks(plain));
    }

    [Fact]
    public void TheSidingIsTakenWhenCarsStandOnTheMain()
    {
        var (g, west, siding, main, east) = Pair(LoopSiding, LoopMain);
        Assert.Contains(siding, Tracks(Run(g, west, east, true, r => r.Blocked = (t, _, _) => t == main)));
        // And when it's only occupied, once the engineer has waited (RoutePlanner's price).
        Assert.Contains(siding, Tracks(Run(g, west, east, true, r => r.TrackPenalty = t => t == main ? 5000 : 0)));
    }

    [Fact]
    public void TheSidingIsReachedDirectlyWhenItIsTheGoal()
    {
        var (g, west, siding, _, _) = Pair(LoopSiding, LoopMain);
        var route = Run(g, west, siding, true);
        Assert.Equal(0, route.Reversals);
        Assert.Equal(new[] { west, siding }, Tracks(route));
    }

    [Fact]
    public void ASidingBesideANamedMainLineIsFoundAndItsCostSharedAlongIt()
    {
        var b = new TrackGraphBuilder();
        var west = Add(b, "main-1", -1000, 0, 0);
        var offLeg = Add(b, "cs-a-d", 0, 25, 2);
        var siding1 = Add(b, "rr-line-1", 25, 400, 5);
        var siding2 = Add(b, "rr-line-2", 400, 975, 5);
        var backLeg = Add(b, "cs-b-d", 975, 1000, 2);
        var mainLeg = Add(b, "cs-a-n", 0, 25, 0);
        var main = Add(b, "main-2", 25, 1000, 0, 985);
        var east = Add(b, "main-3", 1000, 2000, 0);
        var spur = Add(b, "ind-mill", 400, 700, 10);
        b.AddJunction(west, TrackEnd.End, new[] { (offLeg, TrackEnd.Start), (mainLeg, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (backLeg, TrackEnd.End), (main, TrackEnd.End) }, new MapPoint(1000, 0));
        b.Join(offLeg, TrackEnd.End, siding1, TrackEnd.Start);
        b.AddJunction(siding1, TrackEnd.End, new[] { (siding2, TrackEnd.Start), (spur, TrackEnd.Start) }, new MapPoint(400, 5));
        b.Join(siding2, TrackEnd.End, backLeg, TrackEnd.Start);
        b.Join(mainLeg, TrackEnd.End, main, TrackEnd.Start);
        var g = b.Build();
        var p = g.Preference;
        Assert.Equal(1, p.SidingShare(offLeg) + p.SidingShare(siding1) + p.SidingShare(siding2) + p.SidingShare(backLeg), 6);
        Assert.Equal(0.575, p.SidingShare(siding2), 6);
        foreach (var t in new[] { west, mainLeg, main, east, spur })
            Assert.Equal(0, p.SidingShare(t));
        Assert.Contains(main, Tracks(Run(g, west, east, true)));
        Assert.Contains(main, Tracks(Run(g, east, west, false)));
        Assert.Contains(siding1, Tracks(Run(g, west, spur, true, r => r.Goal = new TrackPosition(spur, 100))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoubleTrackIsRunOnTheRight(bool northReversed)
    {
        var (g, west, north, south, east) = Pair("DT-CWNAA 24", "Road 16", northReversed: northReversed);
        Assert.True(g.Preference.IsDouble(north) && g.Preference.IsDouble(south));
        // Eastbound the right is south; westbound, north. The right-hand track may be the diverging one.
        Assert.Contains(south, Tracks(Run(g, west, east, true)));
        Assert.Contains(north, Tracks(Run(g, east, west, false)));
    }

    [Fact]
    public void TheLeftHandTrackIsUsedWhenTheRightIsBlockedOrHoldsTheGoal()
    {
        var (g, west, north, south, east) = Pair("DT-CWNAA 24", "Road 16");
        Assert.Contains(north, Tracks(Run(g, west, east, true, r => r.Blocked = (t, _, _) => t == south)));
        var route = Run(g, west, north, true);
        Assert.Equal(0, route.Reversals);
        Assert.Equal(new[] { west, north }, Tracks(route));
    }

    [Fact]
    public void PassingLoopsYardsAndSinglesAreNotDoubleTrack()
    {
        var (loop, _, a, c, _) = Pair(LoopSiding, LoopMain);
        Assert.False(loop.Preference.IsDouble(a) || loop.Preference.IsDouble(c));
        // Where the map names its main line, a track beside it that isn't main is no second main.
        var (named, w, n, s, _) = Pair("rr-line-1", "main-2", ends: "main-1");
        Assert.False(named.Preference.IsDouble(n) || named.Preference.IsDouble(s) || named.Preference.IsDouble(w));
    }
}
