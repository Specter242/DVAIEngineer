using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class BlockingTrainTests
{
    [Fact]
    public void PairOnSingleTrackSurvivesRealReplansAndWarnsOnce()
    {
        var tracks = new TrackGraphBuilder();
        tracks.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(tracks.Build());
        var east = new NetworkTrain(world, new TrackPosition(0, 496), TrackDirection.Forward, 60) { Owner = 1 };
        var west = new NetworkTrain(world, new TrackPosition(0, 504), TrackDirection.Backward, 60) { Owner = 2 };
        var a = new Engineer();
        var b = new Engineer();
        a.GoTo(new Waypoint(new TrackPosition(0, 900)));
        b.GoTo(new Waypoint(new TrackPosition(0, 100)));
        // Enter the line before the opposing train becomes a stationary obstacle.
        a.Tick(0.2, east.State(), world);
        b.Tick(0.2, west.State(), world);
        Assert.NotNull(a.Route);
        Assert.NotNull(b.Route);
        east.Scan(world.Occupancy);
        west.Scan(world.Occupancy);
        var watch = new DeadlockWatch();
        var edges = new Dictionary<int, int>();
        var warnings = 0;
        var retried = false;
        for (var sample = 0; sample <= 180; sample++)
        {
            world.Now = sample * 0.5;
            world.Meets.NextScan();
            a.Tick(0.5, east.State(), world);
            b.Tick(0.5, west.State(), world);
            retried |= a.Reason == EngineerReason.NoRoute || b.Reason == EngineerReason.NoRoute;
            edges.Clear();
            if (a.ConfirmedBlocker(east.State(), world) is int aBlock)
                edges.Add(1, aBlock);
            if (b.ConfirmedBlocker(west.State(), world) is int bBlock)
                edges.Add(2, bBlock);
            watch.Observe(edges, world.Now, _ => warnings++);
            if (world.Now < DeadlockWatch.PairSeconds)
                Assert.Equal(0, warnings);
        }
        Assert.True(retried);
        Assert.Equal(1, warnings);
        Assert.Single(a.Queue);
        Assert.Single(b.Queue);
        world.Occupancy.Clear();
        Assert.Null(a.ConfirmedBlocker(east.State(), world));
        Assert.Null(b.ConfirmedBlocker(west.State(), world));
    }

    private static FakeWorld Junction()
    {
        var tracks = new TrackGraphBuilder();
        tracks.AddTrack(600, new MapPoint(0, 0), new MapPoint(600, 0));
        tracks.AddTrack(600, new MapPoint(0, 0), new MapPoint(-600, 0));
        tracks.AddTrack(600, new MapPoint(0, 0), new MapPoint(-600, 60));
        tracks.AddJunction(0, TrackEnd.Start, new[] { (1, TrackEnd.Start), (2, TrackEnd.Start) }, new MapPoint(0, 0));
        return new FakeWorld(tracks.Build());
    }

    [Fact]
    public void FouledBranchSurvivesSearchBackoffOnlyWhileSameCarsRemain()
    {
        var world = Junction();
        var train = new NetworkTrain(world, new TrackPosition(0, 8), TrackDirection.Backward, 60);
        var engineer = new Engineer(new EngineerSettings { BlockedReplanAfter = 1 });
        engineer.GoTo(new Waypoint(new TrackPosition(1, 400)));
        engineer.Tick(0.2, train.State(), world);
        world.Occupancy.Add(2, new OccupiedSpan(12, 26, 37));
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(EngineerReason.SwitchBlocked, engineer.Reason);
        Assert.Equal(37, engineer.BlockingTrain);
        engineer.Tick(2, train.State(), world);
        Assert.Null(engineer.Route);
        world.Occupancy.BeginScan().Add(2, new OccupiedSpan(12, 26, 37));
        engineer.Tick(0.2, train.State(), world);
        Assert.Null(engineer.BlockingTrain);
        world.Occupancy.CommitScan();
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(EngineerReason.RouteFouled, engineer.Reason);
        Assert.Equal(37, engineer.ConfirmedBlocker(train.State(), world));
        world.Occupancy.BeginScan().Add(2, new OccupiedSpan(12, 26, 37));
        engineer.Tick(0.2, train.State(), world);
        Assert.Null(engineer.BlockingTrain);
        world.Occupancy.CommitScan();
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(37, engineer.ConfirmedBlocker(train.State(), world));
        engineer.Holding = "Checking equipment";
        engineer.Tick(0.2, train.State(), world);
        Assert.Null(engineer.BlockingTrain);
        engineer.Holding = null;
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(37, engineer.ConfirmedBlocker(train.State(), world));
        world.Occupancy.Clear();
        world.Occupancy.Add(2, new OccupiedSpan(12, 26, 38));
        Assert.Null(engineer.ConfirmedBlocker(train.State(), world));
        engineer.Tick(0.2, train.State(), world);
        Assert.Null(engineer.BlockingTrain);
    }

    [Fact]
    public void ReservationOnlyCountsOnAnUnlinedSwitchAndExpiresWithoutAnotherTick()
    {
        var world = Junction();
        world.Reserve(0, 9);
        var train = new NetworkTrain(world, new TrackPosition(0, 15), TrackDirection.Backward, 60);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(EngineerReason.SwitchBlocked, engineer.Reason);
        Assert.Equal(9, engineer.ConfirmedBlocker(train.State(), world));
        world.Selected[0] = 1;
        Assert.Null(engineer.ConfirmedBlocker(train.State(), world));
        world.Selected[0] = 0;
        world.Now = Interlocking.HoldSeconds;
        Assert.Null(engineer.ConfirmedBlocker(train.State(), world));
        engineer.ClearQueue();
        Assert.Null(engineer.BlockingTrain);
    }

    [Fact]
    public void InterlockingIdentifiesCarsAcrossPointsAndIgnoresOwnUnknownOrExpiredHolds()
    {
        var world = Junction();
        var index = world.Occupancy;
        var locks = new Interlocking(world.Graph, index);
        locks.Reserve(0, 7, 0);
        Assert.Equal(7, locks.BlockingOwner(0, 1, 1));
        Assert.Null(locks.BlockingOwner(0, 7, 1));
        Assert.Null(locks.BlockingOwner(0, 1, Interlocking.HoldSeconds));
        index.Add(1, new OccupiedSpan(0, 2, 7));
        Assert.Equal(7, locks.BlockingOwner(0, 1, 10));
        Assert.Null(locks.BlockingOwner(0, 7, 10));
        index.BeginScan().Add(0, new OccupiedSpan(1, 3, -2));
        Assert.Null(locks.BlockingOwner(0, 1, 10));
        index.CommitScan();
        Assert.Null(locks.BlockingOwner(0, 1, 10));
    }
}
