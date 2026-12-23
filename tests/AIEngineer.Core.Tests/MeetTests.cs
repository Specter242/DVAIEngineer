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
        public int? ReservedByA;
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
    private static Run DriveBoth(FakeWorld world, Engineer a, NetworkTrain ta, Engineer b, NetworkTrain tb, double maxSeconds, Func<bool>? stopWhen = null, bool stopAtReservation = false)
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
                foreach (var (track, span) in world.Standing)
                    world.Occupancy.Add(track, span);
            }
            if (sinceTick >= tick)
            {
                sinceTick = 0;
                outA = Tick(a, ta, world, ref towardA, run.NotesA);
                outB = Tick(b, tb, world, ref towardB, run.NotesB);
                run.Note(time, a, ta, b, tb);
                if (a.ReservedSiding is int reserved)
                {
                    run.ReservedByA = reserved;
                    var estimate = JourneyEstimate.For(g, a, ta.State());
                    Assert.True(estimate.Delayed);
                    Assert.False(estimate.Available);
                    Assert.True(world.Meets.SidingClaimed(reserved));
                    Assert.False(world.Meets.SidingClaimed(reserved, a));
                    Assert.False(Engineer.CanStepAside(world, reserved, tb.State().Length, tb.Owner));
                    if (stopAtReservation)
                        return run;
                }
                if (outB.Toward.HasValue && Math.Abs(tb.SpeedTowardA) > 0.5)
                {
                    var way = Math.Sign(tb.SpeedTowardA);
                    if (firstB == 0)
                        firstB = way;
                    else if (way != firstB)
                        run.BReversed = true;
                }
                if ((a.Queue.Count == 0 && b.Queue.Count == 0) || stopWhen?.Invoke() == true)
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LoopExitWaitsOnlyForAnOpposingRouteAndReleasesOnCancellation(bool approaching)
    {
        var (graph, _, loop, main, east) = Line();
        var world = new FakeWorld(graph);
        var ta = new NetworkTrain(world, new TrackPosition(east, 1200),
            approaching ? TrackDirection.Backward : TrackDirection.Forward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(main, 300), TrackDirection.Forward, 120) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer { MeetPreference = MeetPreference.Priority };
        a.Enqueue(new Waypoint(approaching ? new TrackPosition(loop, 100) : new TrackPosition(east, 1450)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1400)));
        a.Tick(0.2, ta.State(), world);
        b.Tick(0.2, tb.State(), world);
        if (approaching)
        {
            Assert.Equal(100 - Engineer.AsideClear, b.StopAt - b.Progress, 3);
            Assert.False(world.Holds.ContainsKey(1));
        }
        else
            Assert.True(b.StopAt - b.Progress > 100);
        a.ClearQueue();
        b.Tick(0.2, tb.State(), world);
        Assert.True(b.StopAt - b.Progress > 100);
        Assert.Equal(12, world.Holds[1].Owner);
    }

    [Fact]
    public void ChangingTrainIdRemovesThePreviousReportImmediately()
    {
        var (graph, west, _, _, _) = Line();
        var world = new FakeWorld(graph);
        var train = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 50);
        train.SetSpeed(5);
        var engineer = new Engineer();
        engineer.Enqueue(new Waypoint(new TrackPosition(west, 1300)));
        for (var id = 1; id <= 20; id++)
        {
            train.Owner = id;
            engineer.Tick(0.2, train.State(), world);
            Assert.Equal(1, world.Meets.Count);
        }
        engineer.ClearQueue();
        Assert.Equal(0, world.Meets.Count);
    }

    [Fact]
    public void ScanRemovesOnlyReportsOlderThanTheLifetime()
    {
        var (graph, west, _, _, _) = Line();
        var world = new FakeWorld(graph);
        var train = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 50);
        train.SetSpeed(5);
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 1300)));
        b.Enqueue(new Waypoint(new TrackPosition(west, 1300)));
        train.Owner = 1;
        a.Tick(0.2, train.State(), world);
        train.Owner = 2;
        b.Tick(0.2, train.State(), world);
        for (var i = 0; i < MeetBoard.Lifetime; i++)
            world.Meets.NextScan();
        Assert.Equal(2, world.Meets.Count);

        b.Tick(0.2, train.State(), world);
        world.Meets.NextScan();
        Assert.Equal(1, world.Meets.Count);
        b.ClearQueue();
        Assert.Equal(0, world.Meets.Count);
    }

    [Fact]
    public void RefugeMustFitTheWholeTrainAndLeaveBothEndsClear()
    {
        var (graph, _, loop, main, _) = Line();
        var world = new FakeWorld(graph);
        var fit = graph.Length(loop) - 2 * Engineer.AsideClear;
        Assert.True(Engineer.CanStepAside(world, loop, fit, 11));
        Assert.False(Engineer.CanStepAside(world, loop, fit + 0.01, 11));
        world.Occupancy.Add(main, new OccupiedSpan(380, 390, 12));
        Assert.False(Engineer.CanStepAside(world, loop, 50, 11));
        world.Occupancy.Clear();
        world.Occupancy.Add(main, new OccupiedSpan(10, 20, 12));
        Assert.False(Engineer.CanStepAside(world, loop, 50, 11));
        world.Occupancy.Clear();
        world.Occupancy.Add(loop, new OccupiedSpan(180, 200, 12));
        Assert.False(Engineer.CanStepAside(world, loop, 50, 11));
        world.Occupancy.Clear();
        world.JammedSwitches.Add(1);
        Assert.False(Engineer.CanStepAside(world, loop, 50, 11));
        world.JammedSwitches.Clear();
        world.Occupancy.BeginScan();
        Assert.False(Engineer.CanStepAside(world, loop, 50, 11));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(24, false)]
    [InlineData(36, true)]
    public void RefugeChecksThePointsBeyondPlainJoints(double distance, bool clear)
    {
        var b = new TrackGraphBuilder();
        var siding = b.AddTrack(400, default, default);
        var first = b.AddTrack(4, default, default);
        var second = b.AddTrack(distance - 4, default, default);
        var main = b.AddTrack(100, default, default);
        var stem = b.AddTrack(100, default, default);
        b.Join(siding, TrackEnd.End, first, TrackEnd.End);
        b.Join(first, TrackEnd.Start, second, TrackEnd.Start);
        var junction = b.AddJunction(stem, TrackEnd.Start,
            new[] { (second, TrackEnd.End), (main, TrackEnd.Start) }, default);
        var world = new FakeWorld(b.Build());
        Assert.True(Engineer.CanStepAside(world, siding, 50, 11));
        world.Occupancy.Add(main, new OccupiedSpan(25, 30, 12));
        Assert.Equal(clear, Engineer.CanStepAside(world, siding, 50, 11));
        world.Occupancy.Clear();
        world.JammedSwitches.Add(junction);
        Assert.Equal(clear, Engineer.CanStepAside(world, siding, 50, 11));
    }

    [Fact]
    public void ANewOccupantReleasesTheDetourClaimAndPreservesTheOrder()
    {
        var (g, west, loop, _, east) = Line();
        var world = new FakeWorld(g);
        var ta = new NetworkTrain(world, new TrackPosition(west, 1300), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 150) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        var order = new Waypoint(new TrackPosition(west, 60));
        a.Enqueue(order);
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        DriveBoth(world, a, ta, b, tb, maxSeconds: 1800, stopAtReservation: true);
        Assert.Equal(loop, a.ReservedSiding);
        world.Occupancy.Add(loop, new OccupiedSpan(180, 200, 13));
        a.Tick(0.2, ta.State(), world);
        Assert.Null(a.ReservedSiding);
        Assert.False(world.Meets.SidingClaimed(loop));
        Assert.Same(order, Assert.Single(a.Queue));
        Assert.Contains("replanning", a.Status);
    }

    [Fact]
    public void MeetPreferencesAgreeAndTiesUseTheExistingRule()
    {
        foreach (var a in Enum.GetValues<MeetPreference>())
        foreach (var b in Enum.GetValues<MeetPreference>())
        {
            var gives = MeetBoard.Gives(100, 1, a, 50, 2, b);
            Assert.NotEqual(gives, MeetBoard.Gives(50, 2, b, 100, 1, a));
            if (a == b)
                Assert.False(gives);
        }
        Assert.True(MeetBoard.Gives(100, 1, MeetPreference.Yield, 50, 2, MeetPreference.Auto));
        Assert.False(MeetBoard.Gives(50, 2, MeetPreference.Priority, 100, 1, MeetPreference.Auto));
        var engineer = new Engineer();
        engineer.SetWaypoints();
        engineer.MeetPreference = MeetPreference.Priority;
        engineer.Replan();
        Assert.Equal(MeetPreference.Priority, engineer.MeetPreference);
        engineer.SetOff();
        Assert.Equal(MeetPreference.Auto, engineer.MeetPreference);
        engineer.SetWaypoints();
        engineer.MeetPreference = MeetPreference.Yield;
        engineer.SetHelper("Helping");
        Assert.Equal(MeetPreference.Auto, engineer.MeetPreference);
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

    [Theory]
    [InlineData(50, 150, MeetPreference.Auto, MeetPreference.Auto)]
    [InlineData(150, 50, MeetPreference.Yield, MeetPreference.Auto)]
    [InlineData(150, 50, MeetPreference.Auto, MeetPreference.Priority)]
    public void OnTheSingleLineOneTrainStepsAsideIntoTheLoopAndTheOtherWaits(
        double lengthA, double lengthB, MeetPreference preferenceA, MeetPreference preferenceB)
    {
        var (g, west, loop, main, east) = Line();
        var world = new FakeWorld(g);
        // A has just come through the loop westbound. B is setting off east from there.
        var ta = new NetworkTrain(world, new TrackPosition(west, 1300), TrackDirection.Backward, lengthA) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, lengthB) { Owner = 12 };
        var a = new Engineer { MeetPreference = preferenceA };
        var b = new Engineer { MeetPreference = preferenceB };
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));

        // Both already under way: standing, each would bar the other's route from the start.
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800);

        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
        Assert.Contains(run.NotesA, n => n.Contains("stepping aside"));
        Assert.Equal(loop, run.ReservedByA);
        Assert.Null(a.ReservedSiding);
        Assert.False(world.Meets.SidingClaimed(loop));
        Assert.False(run.BReversed, "B, not giving way, backed off");
        Assert.Equal(west, ta.EndA.Track);
        Assert.Equal(east, tb.EndA.Track);
    }

    [Fact]
    public void WaitingInTheSidingRestoresItsReasonBetweenPassChecks()
    {
        var (graph, west, _, _, east) = Line();
        var world = new FakeWorld(graph);
        var ta = new NetworkTrain(world, new TrackPosition(west, 1300), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 150) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        const string waiting = "Stood aside; waiting for the other train to pass";
        DriveBoth(world, a, ta, b, tb, 1800, () => a.Status == waiting);
        Assert.Equal(waiting, a.Status);

        // Leave the opposing route active but make the return path plannable.
        // A sees the overlap and schedules its next pass check two seconds out.
        world.Occupancy.Clear();
        b.Replan();
        b.Tick(0.2, tb.State(), world);
        a.Tick(0.2, ta.State(), world);
        Assert.Equal(EngineerReason.GivingWay, a.Reason);
        a.Holding = "Temporary hold";
        a.Tick(0.2, ta.State(), world);
        Assert.Equal(EngineerReason.ExternalHold, a.Reason);
        a.Holding = null;
        a.Tick(0.2, ta.State(), world);
        Assert.Equal(EngineerReason.GivingWay, a.Reason);
        Assert.Equal(waiting, a.Status);
        world.Occupancy.BeginScan();
        a.Tick(0.2, ta.State(), world);
        Assert.Equal(EngineerReason.PositionsUnknown, a.Reason);
        world.Occupancy.CommitScan();
        a.Tick(0.2, ta.State(), world);
        Assert.Equal(EngineerReason.GivingWay, a.Reason);
        Assert.Equal(waiting, a.Status);
        Assert.Null(a.BlockingTrain);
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

    /// <summary>
    /// The shorter train gives way first, but with a dead line behind it and
    /// no loop it can reach it has nowhere to go: the longer one, with the
    /// loop at its back, steps aside instead (#453).
    /// </summary>
    [Theory]
    [InlineData(50, 150)]
    [InlineData(120, 200)]
    public void WhenTheShorterTrainHasNowhereToGoTheLongerOneStepsAside(double lengthA, double lengthB)
    {
        var (g, west, _, _, east) = Line();
        var world = new FakeWorld(g);
        world.Selected[0] = 1;
        world.Selected[1] = 1;
        var ta = new NetworkTrain(world, new TrackPosition(east, 900), TrackDirection.Backward, lengthA) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(east, 250), TrackDirection.Forward, lengthB) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1450)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        // The shorter one stands until the longer has started to turn off its way, rather than follow it back.
        var followed = 0.0;
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800, stopWhen: () =>
        {
            if (b.ReservedSiding.HasValue && tb.State().EndA.Track == east && tb.State().EndB.Track == east)
                followed = Math.Max(followed, Math.Abs(ta.SpeedTowardA));
            return false;
        });

        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
        Assert.True(followed < 0.1, $"A set off after B at up to {followed:F1} m/s\n{run}");
        Assert.Contains(run.NotesB, n => n.Contains("stepping aside"));
        Assert.DoesNotContain(run.NotesA, n => n.Contains("stepping aside"));
    }

    /// <summary>
    /// Held for something else (a blown fuse) as the longer train takes over giving way, the shorter one still
    /// learns of it: let go again, it doesn't follow the longer one back along the line.
    /// </summary>
    [Fact]
    public void AHeldTrainStillLearnsThatTheOtherGivesWay()
    {
        var (g, west, _, _, east) = Line();
        var world = new FakeWorld(g);
        world.Selected[0] = 1;
        world.Selected[1] = 1;
        var ta = new NetworkTrain(world, new TrackPosition(east, 900), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(east, 250), TrackDirection.Forward, 150) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1450)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        var followed = 0.0;
        var held = 0;
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800, stopWhen: () =>
        {
            if (held == 0 && a.Route == null && a.Reason == EngineerReason.NoRoute)
            {
                held = 1;
                a.Holding = "Traction fuse off";
            }
            else if (held == 1 && b.ReservedSiding.HasValue && Math.Abs(tb.SpeedTowardA) > 1)
            {
                held = 2;
                a.Holding = null;
            }
            if (b.ReservedSiding.HasValue && tb.State().EndA.Track == east && tb.State().EndB.Track == east)
                followed = Math.Max(followed, Math.Abs(ta.SpeedTowardA));
            return false;
        });

        Assert.Equal(2, held);
        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
        Assert.True(followed < 0.1, $"A set off after B at up to {followed:F1} m/s\n{run}");
    }

    /// <summary>
    /// Two trains that meet at the loop's own switch: one leaving the main,
    /// one bound for the loop track, each held by the other at the points (#453).
    /// </summary>
    [Theory]
    [InlineData(150, 400)]
    [InlineData(250, 200)]
    [InlineData(250, 400)]
    [InlineData(300, 200)]
    [InlineData(300, 400)]
    [InlineData(350, 200)]
    [InlineData(350, 400)]
    [InlineData(390, 200)]
    [InlineData(390, 400)]
    public void ATrainMetAtTheLoopSwitchIsLetBy(double startB, double startA)
    {
        var (g, _, loop, main, east) = Line();
        var world = new FakeWorld(g);
        world.Selected[0] = 1;
        world.Selected[1] = 1;
        var ta = new NetworkTrain(world, new TrackPosition(east, startA), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(main, startB), TrackDirection.Forward, 120) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(loop, 100)));
        b.Enqueue(new Waypoint(new TrackPosition(east, 1450)));
        ta.SetSpeed(8);
        tb.SetSpeed(8);
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 1800);

        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}\n{run}");
        Assert.True(b.Queue.Count == 0, $"B didn't finish: {b.Status}\n{run}");
    }

    private static (FakeWorld World, int West, int LoopB, int MainB, int Middle, int LoopA, int MainA) TwoLoops()
    {
        var build = new TrackGraphBuilder();
        var west = build.AddTrack(1500, new MapPoint(-1500, 0), new MapPoint(0, 0));
        var loopB = build.AddTrack(400, new MapPoint(0, 0), new MapPoint(400, 0));
        var mainB = build.AddTrack(400, new MapPoint(0, 0), new MapPoint(400, 0));
        var middle = build.AddTrack(1500, new MapPoint(400, 0), new MapPoint(1900, 0));
        var loopA = build.AddTrack(400, new MapPoint(1900, 0), new MapPoint(2300, 0));
        var mainA = build.AddTrack(400, new MapPoint(1900, 0), new MapPoint(2300, 0));
        var east = build.AddTrack(1500, new MapPoint(2300, 0), new MapPoint(3800, 0));
        build.AddJunction(west, TrackEnd.End, new[] { (loopB, TrackEnd.Start), (mainB, TrackEnd.Start) }, new MapPoint(0, 0));
        build.AddJunction(middle, TrackEnd.Start, new[] { (loopB, TrackEnd.End), (mainB, TrackEnd.End) }, new MapPoint(400, 0));
        build.AddJunction(middle, TrackEnd.End, new[] { (loopA, TrackEnd.Start), (mainA, TrackEnd.Start) }, new MapPoint(1900, 0));
        build.AddJunction(east, TrackEnd.Start, new[] { (loopA, TrackEnd.End), (mainA, TrackEnd.End) }, new MapPoint(2300, 0));
        build.SetYard(loopB, 0, siding: true);
        build.SetYard(loopA, 0, siding: true);
        var world = new FakeWorld(build.Build());
        for (var j = 0; j < 4; j++)
            world.Selected[j] = 1;
        return (world, west, loopB, mainB, middle, loopA, mainA);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AtOppositeLoopExitsOnlyOneCrewEnters(bool aFirst)
    {
        var (world, _, loopB, mainB, _, loopA, mainA) = TwoLoops();
        var ta = new NetworkTrain(world, new TrackPosition(mainA, 100), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(mainB, 300), TrackDirection.Forward, 120) { Owner = 12 };
        var a = new Engineer { MeetPreference = MeetPreference.Priority };
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(loopB, 100)));
        b.Enqueue(new Waypoint(new TrackPosition(loopA, 300)));
        if (aFirst)
            a.Tick(0.2, ta.State(), world);
        b.Tick(0.2, tb.State(), world);
        a.Tick(0.2, ta.State(), world);
        b.Tick(0.2, tb.State(), world);
        Assert.True(a.StopAt - a.Progress > 100);
        Assert.Equal(100 - Engineer.AsideClear, b.StopAt - b.Progress, 3);
    }

    /// <summary>
    /// A loop behind each train. The shorter one sets off for its own, and cars then close the way to it: with
    /// nowhere left to go, it has to leave the longer one able to step aside into the other loop.
    /// </summary>
    [Theory]
    [InlineData(50, 150)]
    [InlineData(100, 200)]
    public void WhenTheWayToItsRefugeClosesTheOtherTrainStepsAside(double lengthA, double lengthB)
    {
        var (world, west, _, _, middle, loopA, mainA) = TwoLoops();
        var ta = new NetworkTrain(world, new TrackPosition(middle, 800), TrackDirection.Backward, lengthA) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(middle, 500), TrackDirection.Forward, lengthB) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        a.Enqueue(new Waypoint(new TrackPosition(west, 60)));
        b.Enqueue(new Waypoint(new TrackPosition(middle, 1200)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        DriveBoth(world, a, ta, b, tb, maxSeconds: 1800, stopWhen: () => a.ReservedSiding.HasValue && a.Route != null);
        Assert.Contains(a.ReservedSiding!.Value, new[] { loopA, mainA });

        // Another train's cars come to stand across the way there, short of both tracks of that loop.
        world.Standing.Add((middle, new OccupiedSpan(1440, 1455, 13)));
        a.Replan();
        var followed = 0.0;
        var run = DriveBoth(world, a, ta, b, tb, maxSeconds: 3600, stopWhen: () =>
        {
            if (b.ReservedSiding.HasValue && tb.State().EndA.Track == middle && tb.State().EndB.Track == middle)
                followed = Math.Max(followed, Math.Abs(ta.SpeedTowardA));
            return a.Queue.Count == 0;
        });
        Assert.True(followed < 0.1, $"A set off after B at up to {followed:F1} m/s\n{run}");
        Assert.True(a.Queue.Count == 0, $"A didn't finish: {a.Status}; B: {b.Status}\n{run}");
        Assert.Contains(run.NotesB, n => n.Contains("stepping aside"));
    }

    [Fact]
    public void ARefugeItCanNoLongerReachIsGivenUpAndTheOrderGoesOn()
    {
        var (g, west, loop, _, east) = Line();
        var world = new FakeWorld(g);
        var ta = new NetworkTrain(world, new TrackPosition(west, 1300), TrackDirection.Backward, 50) { Owner = 11 };
        var tb = new NetworkTrain(world, new TrackPosition(west, 400), TrackDirection.Forward, 150) { Owner = 12 };
        var a = new Engineer();
        var b = new Engineer();
        var order = new Waypoint(new TrackPosition(west, 60));
        a.Enqueue(order);
        b.Enqueue(new Waypoint(new TrackPosition(east, 1300)));
        ta.SetSpeed(5);
        tb.SetSpeed(5);
        DriveBoth(world, a, ta, b, tb, maxSeconds: 1800, stopAtReservation: true);
        Assert.Equal(loop, a.ReservedSiding);

        // Another train's cars come to stand between it and the loop, and it has to plan again.
        world.Occupancy.Add(west, new OccupiedSpan(1480, 1495, 13));
        a.Replan();
        a.Tick(0.2, ta.State(), world);
        Assert.Null(a.ReservedSiding);
        Assert.Same(order, Assert.Single(a.Queue));

        // The train it met goes: nothing is left to give way to, whatever the refuge does.
        world.Occupancy.Clear();
        world.Occupancy.Add(west, new OccupiedSpan(1480, 1495, 13));
        b.ClearQueue();
        for (var i = 0; i < 100; i++)
            a.Tick(0.2, ta.State(), world);
        Assert.NotNull(a.Route);
        Assert.Equal(west, a.Route!.Legs[^1].Pieces[^1].Track);
    }
}
