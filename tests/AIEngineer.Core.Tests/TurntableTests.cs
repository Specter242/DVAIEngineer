using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class TurntableTests
{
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
