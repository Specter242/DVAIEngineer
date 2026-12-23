using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class EngineerStatusTests
{
    private readonly Engineer engineer = new();
    private readonly FakeWorld world;
    private readonly TrainState train;

    public EngineerStatusTests()
    {
        var tracks = new TrackGraphBuilder();
        tracks.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        world = new FakeWorld(tracks.Build());
        train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 50).State();
        world.Occupancy.Add(0, new OccupiedSpan(300, 400, 2));
        engineer.GoTo(new Waypoint(new TrackPosition(0, 800)));
        engineer.Tick(0.2, train, world);
        Assert.Equal(EngineerReason.NoRoute, engineer.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TemporaryInterruptionRestoresRetryReasonWithoutRepeatingSearch(bool scan)
    {
        var original = engineer.Status;
        engineer.Note = null;
        if (scan)
            world.Occupancy.BeginScan();
        else
            engineer.Holding = "Waiting for a loading machine";
        engineer.Tick(0.2, train, world);
        Assert.Equal(scan ? EngineerReason.PositionsUnknown : EngineerReason.ExternalHold, engineer.Reason);
        // Clear the physical obstruction too. A fresh search would now succeed,
        // but the minimum retry interval still applies.
        if (scan)
            world.Occupancy.CommitScan();
        else
        {
            engineer.Holding = null;
            world.Occupancy.Clear();
        }
        engineer.Tick(0.2, train, world);
        Assert.Equal(EngineerReason.NoRoute, engineer.Reason);
        Assert.True(engineer.RouteUnavailable);
        Assert.Equal(original, engineer.Status);
        Assert.Null(engineer.Route);
        Assert.Null(engineer.Note);
        engineer.Tick(engineer.Settings.ReplanInterval, train, world);
        Assert.NotNull(engineer.Route);
        Assert.False(engineer.RouteUnavailable);
    }

    [Fact]
    public void CancelImmediatelyClearsRouteFailure()
    {
        engineer.CancelOrders();
        Assert.Equal("Orders canceled", engineer.Status);
        Assert.Equal(EngineerReason.None, engineer.Reason);
        Assert.False(engineer.RouteUnavailable);
        Assert.Null(engineer.BlockingTrain);
    }

    [Fact]
    public void OnlyChangingTheHeadDiscardsItsReason()
    {
        var replacement = new Waypoint(new TrackPosition(0, 200));
        engineer.Enqueue(replacement);
        engineer.RemoveAt(1);
        Assert.Equal(EngineerReason.NoRoute, engineer.Reason);
        engineer.Enqueue(replacement);
        engineer.RemoveAt(0);
        Assert.Equal("Next order", engineer.Status);
        Assert.Equal(EngineerReason.None, engineer.Reason);
        engineer.Tick(0.2, train, world);
        Assert.NotNull(engineer.Route);
        engineer.ClearQueue();
        Assert.Equal("Waiting for orders", engineer.Status);
        Assert.Equal(EngineerReason.None, engineer.Reason);
    }

    [Fact]
    public void ReplacementKeepsARequestedHoldButDropsTheOldRetry()
    {
        Assert.True(engineer.Pause());
        engineer.GoTo(new Waypoint(new TrackPosition(0, 200)));
        Assert.Equal(EngineerReason.RequestedHold, engineer.Reason);
        Assert.True(engineer.TryResume(train, world));
        engineer.Tick(0.2, train, world);
        Assert.NotNull(engineer.Route);
        Assert.False(engineer.RouteUnavailable);
    }
}
