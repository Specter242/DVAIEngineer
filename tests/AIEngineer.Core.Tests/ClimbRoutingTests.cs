using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class ClimbRoutingTests
{
    [Theory]
    [InlineData(100, 160, 600, 14, false, 0)] // Light train takes the shortcut.
    [InlineData(600, 160, 600, 14, false, 1)] // Enough grip, but only 4.6 m/s uphill.
    [InlineData(600, 160, 2000, 14, false, 0)] // More power restores the shortcut.
    [InlineData(600, 100, 2000, 14, false, 1)] // Power can't overcome inadequate grip.
    [InlineData(600, 100, 2000, 14, true, 0)] // Returning, the steep section is downhill.
    [InlineData(600, 160, 600, 4, false, 0)] // No time lost at a low speed cap.
    [InlineData(600, 0, 0, 14, false, 0)] // No telemetry.
    [InlineData(600, 160, 2000, 14, false, 1, true)] // 3% exceeds grip, 2% is attainable at the cap.
    [InlineData(100, 160, 2000, 14, false, 0, true)]
    public void OrdersChooseByTrainAndDirection(double tonnes, double kn, double kw, double cap, bool reverse, int branch,
        bool sustained = false)
    {
        // Both ways gain the same height. The sustained climb gains 60 m,
        // the shorter rolling profile gains 10 m then drops 5 m.
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(200, default, default);
        var shortcut = b.AddTrack(sustained ? 2000 : 1000, default, default,
            grades: sustained ? new[] { 0.03 } : new[] { 0.02, -0.01 });
        var bypass = b.AddTrack(sustained ? 3000 : 1500, default, default,
            grades: new[] { sustained ? 0.02 : 5.0 / 1500 });
        var east = b.AddTrack(200, default, default);
        b.AddJunction(west, TrackEnd.End, new[] { (shortcut, TrackEnd.Start), (bypass, TrackEnd.Start) }, default);
        b.AddJunction(east, TrackEnd.Start, new[] { (shortcut, TrackEnd.End), (bypass, TrackEnd.End) }, default);
        var graph = b.Build();
        var posted = PostedSpeed.Apply(graph, Enumerable.Repeat(new SpeedLimitProfile([0], [20]), 4).ToArray(), new double[4]);
        Assert.NotSame(graph, posted);
        Assert.Same(graph.Preference, posted.Preference);
        var world = new FakeWorld(posted);
        var start = reverse ? east : west;
        var train = new TrainState
        {
            EndA = new TrackPosition(start, 150), OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(start, 50), OutwardB = TrackDirection.Backward,
            Length = 100, TrainMass = tonnes * 1000, GripForce = kn * 1000, WheelPower = kw * 1000,
        };
        var order = new Waypoint(new TrackPosition(reverse ? west : east, 100));
        var plan = RoutePlanner.Plan(order, train, world, null, maxSpeed: cap);
        var leg = Assert.Single(plan.Route.Legs);
        Assert.Equal(2, leg.Switches.Count);
        Assert.All(leg.Switches, s => Assert.Equal(branch, s.Branch));
    }

    [Fact]
    public void OnlyTheClimbBeforeTheStopCountsAndAStallRiskStillAllowsTheOnlyRoute()
    {
        var b = new TrackGraphBuilder();
        var t = b.AddTrack(400, default, default, grades: new[] { 0.0, 0.03 });
        var router = new Router(b.Build());
        var request = new RouteRequest
        {
            EndA = new TrackPosition(t, 100), OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(t, 50), OutwardB = TrackDirection.Backward,
            TrainLength = 50, Goal = new TrackPosition(t, 180),
            Climb = new ClimbCost(600000, 100000, 600000, 14),
        };
        Assert.Equal(80, router.Find(request).SearchCost);
        request.Goal = new TrackPosition(t, 300);
        var route = router.Find(request);
        Assert.Equal(200, Assert.Single(route.Legs).Length);
        Assert.True(route.SearchCost > 200);
    }

    [Fact]
    public void ACurveAlreadySlowerThanTheClimbDoesNotPayTwice()
    {
        var b = new TrackGraphBuilder();
        var limits = new SpeedLimitProfile(new[] { 0.0, 60 }, new[] { 3.0, 14 });
        var t = b.AddTrack(100, default, default, limits, new[] { 0.02 });
        var graph = b.Build();
        var climb = new ClimbCost(600000, 160000, 600000, 14);
        Assert.Equal(0, climb.Extra(graph, t, 0, 60));
        Assert.Equal(40 * (14 * 9.81 * 0.022 - 1), climb.Extra(graph, t, 0, 100), 6);
    }
}
