using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class TurntableTests
{
    private sealed class TableWorld(TrackGraph graph) : FakeWorld(graph), ITurntableControl
    {
        public int Requests;

        public bool TryAlign(Waypoint order, TrainState train, ConsistEnd? leader, bool avoid, double maxSpeed)
        {
            Requests++;
            return true;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RequestsAlignmentOnlyAtRestAndWaitsForLiveLinks(bool moving)
    {
        var builder = new TrackGraphBuilder();
        var stall = builder.AddTrack(100, default, default);
        var bridge = builder.AddTrack(30, default, default);
        var lead = builder.AddTrack(200, default, default);
        var graph = builder.Build();
        var world = new TableWorld(graph);
        var train = new NetworkTrain(world, new TrackPosition(stall, 70), TrackDirection.Forward, 20).State();
        train.SpeedTowardA = moving ? -1 : 0;
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(lead, 100)));
        engineer.Tick(0.2, train, world);
        Assert.Equal(moving ? 0 : 1, world.Requests);
        Assert.Null(engineer.Route);
        if (moving)
            return;

        Assert.False(engineer.RouteUnavailable);
        var aligned = new TableWorld(graph.WithAlignedBridge(bridge, stall, TrackEnd.End, lead, TrackEnd.Start));
        engineer.Tick(0.2, train, aligned);
        Assert.True(Turntables.UsesBridge(engineer.Route, bridge));
        Assert.Equal(0, aligned.Requests);
    }

    [Theory]
    [InlineData(TrackEnd.Start, 2, 35)]
    [InlineData(TrackEnd.End, 98, 65)]
    public void PitChecksIncludeOverhangMovingApproachesAndIncompleteScans(TrackEnd end, double near, double far)
    {
        var cars = new OccupancyIndex();
        bool Clear() => Turntables.ClearApproach(cars, 1, 100, end);
        cars.Add(1, new OccupiedSpan(far, far, 7));
        Assert.True(Clear());
        cars.MarkMoving(7);
        Assert.False(Clear());
        cars.Clear();
        cars.Add(1, new OccupiedSpan(near, near, 8));
        Assert.False(Clear());
        cars.Clear();
        Assert.True(Clear());
        cars.BeginScan();
        Assert.False(Clear());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyTheAlignedThroughPathIsUsable(bool reverse)
    {
        var b = new TrackGraphBuilder();
        var a = b.AddTrack(200, default, default);
        var bridge = b.AddTrack(30, default, default);
        var c = b.AddTrack(200, default, default);
        var d = b.AddTrack(200, default, default);
        var isolated = b.Build();
        var aligned = isolated.WithAlignedBridge(bridge, a, TrackEnd.End, c, TrackEnd.Start);
        var rotated = isolated.WithAlignedBridge(bridge, a, TrackEnd.End, d, TrackEnd.Start);
        Assert.Empty(isolated.Links(a, TrackEnd.End));
        Assert.Same(aligned, aligned.WithAlignedBridge(bridge, a, TrackEnd.End, d, TrackEnd.Start));
        Assert.Equal(5 / 3.6, aligned.Limits(bridge).MinLimit(0, 30));
        var world = new FakeWorld(aligned);
        var train = new NetworkTrain(world, new TrackPosition(reverse ? c : a, 100),
            reverse ? TrackDirection.Backward : TrackDirection.Forward, 20);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(reverse ? a : c, 100)));
        engineer.Tick(0.2, train.State(), world);
        var route = Assert.IsType<Route>(engineer.Route);
        Assert.True(Turntables.UsesBridge(route, bridge));
        Assert.False(Turntables.UsesBridge(route, d));
        Assert.True(route.StillConnected(aligned, 0));
        Assert.False(route.StillConnected(rotated, 0));
        Assert.False(route.StillConnected(isolated, 0));
        var conductor = new Conductor();
        Assert.True(conductor.Plan(new Waypoint(new TrackPosition(reverse ? a : c, 100)), false, train.State(), world));
        Assert.Equal(ConductorExecution.Started, conductor.Execute(train.State(), world));
        conductor.Tick(0.2, train.State(), world);
        Assert.NotNull(conductor.Route);
        conductor.Tick(0.2, train.State(), new FakeWorld(rotated));
        Assert.Null(conductor.Route);
        engineer.Tick(0.2, train.State(), new FakeWorld(rotated));
        Assert.Null(engineer.Route);
        Assert.True(route.StillConnected(aligned, 0));
    }
}
