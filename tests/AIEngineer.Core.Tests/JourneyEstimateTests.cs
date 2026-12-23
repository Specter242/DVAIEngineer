using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class JourneyEstimateTests
{
    private static TrackGraph Line(SpeedLimitProfile? limits = null, double grade = 0)
    {
        var b = new TrackGraphBuilder();
        b.AddTrack(1200, default, default, limits, new[] { grade });
        return b.Build();
    }

    private static Route Trip(bool reverse = false) => new(new[]
    {
        new RouteLeg(new[] { new RoutePiece(0, reverse ? 1200 : 0, reverse ? 0 : 1200) },
            Array.Empty<SwitchSetting>(), ConsistEnd.A, false),
    });

    [Fact]
    public void FlatRunAllowsForBrakingAndProgress()
    {
        var graph = Line();
        var settings = new EngineerSettings { MaxSpeed = 10 };
        var train = new TrainState { SpeedTowardA = 10, Length = 15 };
        var route = Trip();
        var full = JourneyEstimate.Calculate(graph, route, 0, 0, train, settings);
        var part = JourneyEstimate.Calculate(graph, route, 0, 600, train, settings);
        Assert.True(full.Available);
        Assert.False(full.Delayed);
        Assert.Equal(1200, full.Meters);
        Assert.Equal(600, part.Meters);
        Assert.InRange(full.Seconds, 121, 155);
        Assert.Equal(60, full.Seconds - part.Seconds, 6);
        train.DrivetrainMaxSpeed = 5;
        Assert.True(JourneyEstimate.Calculate(graph, route, 0, 0, train, settings).Seconds >= 240);
        Assert.False(JourneyEstimate.Calculate(graph, route, 0, 1200, train, settings).Available);
    }

    [Fact]
    public void LimitAppliesUntilTheTailClearsInEitherDirection()
    {
        var graph = Line(new SpeedLimitProfile(new[] { 0d, 450, 750 }, new[] { 15d, 3, 15 }));
        var settings = new EngineerSettings { MaxSpeed = 15 };
        var train = new TrainState { Length = 15, SpeedTowardA = 15 };
        var shortTime = JourneyEstimate.Calculate(graph, Trip(), 0, 0, train, settings);
        train.Length = 195;
        foreach (var reverse in new[] { false, true })
        {
            var longer = JourneyEstimate.Calculate(graph, Trip(reverse), 0, 0, train, settings);
            Assert.True(longer.Seconds > shortTime.Seconds + 30);
        }
    }

    [Fact]
    public void PowerAndGripMatterUphill()
    {
        var graph = Line(grade: 0.02);
        var settings = new EngineerSettings();
        var train = new TrainState { CarCount = 12, TrainMass = 600000, WheelPower = 600000, GripForce = 160000 };
        var uphill = JourneyEstimate.Calculate(graph, Trip(), 0, 0, train, settings);
        var downhill = JourneyEstimate.Calculate(graph, Trip(true), 0, 0, train, settings);
        Assert.True(uphill.Seconds > downhill.Seconds);
        train.GripForce = 100000;
        var uncertain = JourneyEstimate.Calculate(graph, Trip(), 0, 0, train, settings);
        Assert.True(uncertain.Delayed);
        Assert.False(uncertain.Available);
    }

    [Fact]
    public void ReversalAddsAStopButDoesNotChargeForTheOverlap()
    {
        var graph = Line();
        var route = new Route(new[]
        {
            new RouteLeg(new[] { new RoutePiece(0, 0, 600) }, Array.Empty<SwitchSetting>(), ConsistEnd.A, true),
            new RouteLeg(new[] { new RoutePiece(0, 600, 0) }, Array.Empty<SwitchSetting>(), ConsistEnd.B, false, 100),
        });
        var settings = new EngineerSettings();
        var train = new TrainState { Length = 100 };
        var both = JourneyEstimate.Calculate(graph, route, 0, 0, train, settings);
        Assert.Equal(1100, both.Meters);
        Assert.True(both.Seconds > JourneyEstimate.Calculate(graph, Trip(), 0, 100, train, settings).Seconds);
        Assert.Equal(450, JourneyEstimate.Calculate(graph, route, 1, 150, train, settings).Meters);
    }

    [Fact]
    public void PickupEndsAtTheMarkerOrTheIdentifiedCutRatherThanTheEndOfTheSearch()
    {
        var world = new FakeWorld(Line());
        var train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 60);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(0, 800), WaypointAction.Couple) { PickupOwner = 9 });
        var state = train.State();
        engineer.Tick(0.2, state, world);
        Assert.Equal(700 + Engineer.CoupleSearch, engineer.ActiveLeg.Length - engineer.Progress, 6);
        var empty = JourneyEstimate.For(world.Graph, engineer, state);
        Assert.True(empty.Available);
        Assert.Equal(700, empty.Meters, 6);

        // A known pickup can be beyond the marker or a little short of it.
        foreach (var offset in new[] { 835d, 780d })
        {
            world.Occupancy.Clear();
            world.Occupancy.Add(0, new OccupiedSpan(offset, offset + 20, 9));
            engineer.Tick(0.2, state, world);
            var target = JourneyEstimate.For(world.Graph, engineer, state);
            Assert.True(target.Available);
            Assert.Equal(offset - 100, target.Meters, 6);
        }

        // Another train rolls between the engineer and the intended cut.
        // The shortened stop is visible before the engineer reports a wait.
        world.Occupancy.Add(0, new OccupiedSpan(500, 530, 8));
        engineer.Tick(0.2, state, world);
        Assert.True(engineer.StopAt < 700);
        Assert.Equal(EngineerReason.None, engineer.Reason);
        var blocked = JourneyEstimate.For(world.Graph, engineer, state);
        Assert.True(blocked.Delayed);
        Assert.False(blocked.Available);
    }

    [Fact]
    public void ScheduledDwellHasNoArrivalEstimate()
    {
        var world = new FakeWorld(Line());
        var train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 60);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(train.EndA) { Here = true, WaitSeconds = 30 });
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
        var dwell = JourneyEstimate.For(world.Graph, engineer, train.State());
        Assert.False(dwell.Available);
        Assert.False(dwell.Delayed);
    }

    [Fact]
    public void FlatLineEstimateIsWithinAQuarterOfSimulatedTravelTime()
    {
        var world = new FakeWorld(Line());
        var train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 100);
        train.SetSpeed(10);
        var engineer = new Engineer(new EngineerSettings { MaxSpeed = 10 });
        engineer.GoTo(new Waypoint(new TrackPosition(0, 1100)));
        var state = train.State();
        engineer.Tick(0.2, state, world);
        var initial = JourneyEstimate.For(world.Graph, engineer, state);
        Assert.True(initial.Available);
        Assert.Equal(1000, initial.Meters, 6);
        var actual = Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.InRange(initial.Seconds / actual, 0.75, 1.25);
    }

    [Fact]
    public void AnExternalHoldSuppressesTheArrivalTime()
    {
        var graph = Line();
        var engineer = new Engineer();
        var train = new TrainState { OnTrack = true, CanMove = true };
        Assert.False(JourneyEstimate.For(graph, engineer, train).Delayed);
        engineer.GoTo(new Waypoint(new TrackPosition(0, 900)));
        engineer.Holding = "Waiting for permission";
        var eta = JourneyEstimate.For(graph, engineer, train);
        Assert.True(eta.Delayed);
        Assert.False(eta.Available);
    }
}
