using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

/// <summary>
/// Two engineers' trains met face to face on one line (#331, a player on
/// Nexus, 2026-12-13: "when two cars meet on the same track, they will give
/// way to each other instead of one car avoiding the other and waiting").
/// One gives way, by a way round or by stepping aside; the other waits.
/// </summary>
public class MeetTests
{
    /// <summary>
    /// West (track 0, 1500 m), a passing loop of two 400 m tracks (the
    /// loop track 1 a yard's car track, branch 0 at each switch; the main
    /// track 2, branch 1), and east (track 3, 1500 m).
    /// </summary>
    private static (TrackGraph Graph, int West, int Loop, int Main, int East) Line()
    {
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(1500, new MapPoint(-1500, 0), new MapPoint(0, 0));
        var loop = b.AddTrack(400, new MapPoint(0, 0), new MapPoint(400, 0));
        var main = b.AddTrack(400, new MapPoint(0, 0), new MapPoint(400, 0));
        var east = b.AddTrack(1500, new MapPoint(400, 0), new MapPoint(1900, 0));
        b.AddJunction(west, TrackEnd.End, new[] { (loop, TrackEnd.Start), (main, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (loop, TrackEnd.End), (main, TrackEnd.End) }, new MapPoint(400, 0));
        b.SetYard(loop, 0, siding: true);
        return (b.Build(), west, loop, main, east);
    }

    private sealed class Run
    {
        public readonly List<string> NotesA = new();
        public readonly List<string> NotesB = new();
        public bool BReversed;
        public double Closest = double.PositiveInfinity;
        public double Time;
        public readonly List<string> Trace = new();
        private string? lastA, lastB;

        public void Note(double time, Engineer a, NetworkTrain ta, Engineer b, NetworkTrain tb)
        {
            if (a.Status != lastA || b.Status != lastB || Math.Abs(time % 5) < 0.2)
                Trace.Add($"{time:F1}: A[{ta.EndA} {ta.SpeedTowardA:F1}] {a.Status} | B[{tb.EndA} {tb.SpeedTowardA:F1}] {b.Status}");
            lastA = a.Status;
            lastB = b.Status;
        }

        public override string ToString() => string.Join("\n", Trace.Take(70));
    }

    /// <summary>
    /// Drives two engineers' trains together: the cars scanned twice a
    /// second into the shared index (and the meet board's scan counted), a
    /// switch with a train near its points never thrown, each engineer
    /// ticking at 5 Hz. Ends when both queues are empty.
    /// </summary>
    private static Run DriveBoth(FakeWorld world, Engineer a, NetworkTrain ta, Engineer b, NetworkTrain tb, double maxSeconds)
    {
        const double physicsDt = 0.02;
        const double tick = 0.2;
        const double scan = 0.5;
        var run = new Run();
        var outA = new EngineerOutput();
        var outB = new EngineerOutput();
        var towardA = ConsistEnd.A;
        var towardB = ConsistEnd.A;
        var firstB = 0;
        var g = world.Graph;
        // The game's switches: never thrown with another train's car near the points, nor any under the train.
        world.CarsAtPoints = (j, ignore) =>
        {
            var info = g.Junction(j);
            if (Near(world, info.StemTrack, info.StemEnd, ignore))
                return true;
            foreach (var (track, end) in info.Branches)
                if (Near(world, track, end, ignore))
                    return true;
            return false;
        };
        var sinceTick = tick;
        var sinceScan = scan;
        for (var time = 0.0; time < maxSeconds; time += physicsDt, sinceTick += physicsDt, sinceScan += physicsDt)
        {
            run.Time = time;
            world.Now = time;
            if (sinceScan >= scan)
            {
                sinceScan = 0;
                world.Occupancy.Clear();
                world.Meets.NextScan();
                ta.Scan(world.Occupancy);
                tb.Scan(world.Occupancy);
            }
            if (sinceTick >= tick)
            {
                sinceTick = 0;
                outA = Tick(a, ta, world, ref towardA, run.NotesA);
                outB = Tick(b, tb, world, ref towardB, run.NotesB);
                run.Note(time, a, ta, b, tb);
                if (outB.Toward.HasValue && Math.Abs(tb.SpeedTowardA) > 0.5)
                {
                    var way = Math.Sign(tb.SpeedTowardA);
                    if (firstB == 0)
                        firstB = way;
                    else if (way != firstB)
                        run.BReversed = true;
                }
                if (a.Queue.Count == 0 && b.Queue.Count == 0)
                    break;
            }
            ta.Step(outA, towardA, physicsDt);
            tb.Step(outB, towardB, physicsDt);
            if (ta.Derailed || tb.Derailed)
                throw new InvalidOperationException($"derailed at t={time:F1}: A {a.Status}; B {b.Status}");
            run.Closest = Math.Min(run.Closest, Gap(world, ta, tb));
            if (run.Closest < 0.5)
                throw new InvalidOperationException($"collided at t={time:F1}: A {a.Status}; B {b.Status}\n{run}");
        }
        return run;
    }

    private static bool Near(FakeWorld world, int track, TrackEnd end, int ignore)
    {
        var at = world.Graph.OffsetOf(track, end);
        return world.Occupancy.IsOccupied(track, at - 3, at + 3, ignore);
    }

    private static EngineerOutput Tick(Engineer engineer, NetworkTrain train, FakeWorld world, ref ConsistEnd toward, List<string> notes)
    {
        var state = train.State();
        state.Reverser = toward;
        var output = engineer.Tick(0.2, state, world);
        if (engineer.Note != null)
        {
            notes.Add(engineer.Note);
            engineer.Note = null;
        }
        if (output.Toward.HasValue)
        {
            if (output.Toward.Value != toward && Math.Abs(train.SpeedTowardA) > 0.1)
                throw new InvalidOperationException($"reversed at {train.SpeedTowardA:F2} m/s: {engineer.Status}");
            toward = output.Toward.Value;
        }
        return output;
    }

    /// <summary>The least distance between the two trains where they share a track; infinity if they share none.</summary>
    private static double Gap(FakeWorld world, NetworkTrain ta, NetworkTrain tb)
    {
        var occupancy = new OccupancyIndex();
        ta.Scan(occupancy, markMoving: false);
        var spansA = new List<OccupiedSpan>();
        var best = double.PositiveInfinity;
        var other = new OccupancyIndex();
        tb.Scan(other, markMoving: false);
        var spansB = new List<OccupiedSpan>();
        for (var t = 0; t < world.Graph.TrackCount; t++)
        {
            occupancy.Standing(t, int.MinValue, spansA);
            other.Standing(t, int.MinValue, spansB);
            foreach (var sa in spansA)
                foreach (var sb in spansB)
                    best = Math.Min(best, Math.Max(sa.From, sb.From) <= Math.Min(sa.To, sb.To) ? 0 : Math.Max(sb.From - sa.To, sa.From - sb.To));
        }
        return best;
    }

    [Fact]
    public void TheShorterTrainGivesWay()
    {
        Assert.True(MeetBoard.Gives(50, 7, 200, 3));
        Assert.False(MeetBoard.Gives(200, 3, 50, 7));
        // Alike: the higher id gives way, so both engineers agree.
        Assert.True(MeetBoard.Gives(100, 9, 102, 4));
        Assert.False(MeetBoard.Gives(102, 4, 100, 9));
    }

    [Fact]
    public void MetOnTheSingleLineTheShorterTrainStepsAsideIntoTheLoopAndTheOtherWaits()
    {
        var (g, west, loop, main, east) = Line();
        var world = new FakeWorld(g);
        // A, 50 m, just through the loop heading west for the far west end; B, 150 m, setting off east from there.
        var ta = new NetworkTrain(world, new TrackPosition(west, 1300), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 150) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));

        // Both already under way: standing, each would bar the other's route from the start.
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800);

        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
        Assert.Contains(run.NotesA, n => n.Contains("stepping aside"));
        Assert.False(run.BReversed, "B, not giving way, backed off");
        Assert.Equal(west, ta.EndA.Track);
        Assert.Equal(east, tb.EndA.Track);
    }

    [Fact]
    public void WithAWayRoundTheTrainGivingWayTakesItAndTheOtherHoldsItsLine()
    {
        var (g, west, loop, main, east) = Line();
        var world = new FakeWorld(g);
        // Both on the main through the loop, nose to nose: A, the shorter, may go round by the loop track.
        var ta = new NetworkTrain(world, new TrackPosition(east, 200), TrackDirection.Backward, 50) { Owner = 21 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 1450), TrackDirection.Forward, 150) { Owner = 22 };
        world.Selected[0] = 1;
        world.Selected[1] = 1;
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 300)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));

        // Both already under way: standing, each would bar the other's route from the start.
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800);

        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
        Assert.False(run.BReversed, "B, not giving way, backed off");
    }
}
