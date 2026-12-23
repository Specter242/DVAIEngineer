using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class OrderGoalTests
{
    /// <summary>
    /// A switch at the origin: stem (track 0) 600 m east, branch 0 (track 1)
    /// 600 m west, branch 1 (track 2) 600 m west-southwest. Dead ends beyond.
    /// </summary>
    private static (FakeWorld World, int Junction) Wye()
    {
        var b = new TrackGraphBuilder();
        var stem = b.AddTrack(600, new MapPoint(0, 0), new MapPoint(600, 0));
        var straight = b.AddTrack(600, new MapPoint(0, 0), new MapPoint(-600, 0));
        var diverging = b.AddTrack(600, new MapPoint(0, 0), new MapPoint(-600, -60));
        var j = b.AddJunction(stem, TrackEnd.Start, new[] { (straight, TrackEnd.Start), (diverging, TrackEnd.Start) }, new MapPoint(0, 0));
        return (new FakeWorld(b.Build()), j);
    }

    [Fact]
    public void DeliveryChecksMarginsAndOnlyCountsLegalShoves()
    {
        var (world, _) = Wye();
        var clear = Array.Empty<OccupiedSpan>();
        Assert.True(OrderGoals.CanSetOut(world.Graph, 2, 550, clear, _ => false));
        Assert.False(OrderGoals.CanSetOut(world.Graph, 2, 590, clear, _ => false));
        var cars = new[] { new OccupiedSpan(70, 160, owner: 9) };
        Assert.False(OrderGoals.CanSetOut(world.Graph, 2, 100, cars, _ => false));
        Assert.True(OrderGoals.CanSetOut(world.Graph, 2, 100, cars, id => id == 9));
        Assert.False(OrderGoals.CanSetOut(world.Graph, 2, 510, cars, _ => true));
    }

    [Fact]
    public void ATrackIsEnteredByEachEndWithTrackBeyondIt()
    {
        var (world, _) = Wye();
        // The diverging branch: in by its switch end only (its far end is a buffer stop).
        var goals = OrderGoals.OnTrack(world.Graph, 2, trainLength: 80);
        var goal = Assert.Single(goals);
        Assert.Equal(new TrackPosition(2, 95), goal.Position);
        Assert.Equal(TrackDirection.Forward, goal.Arrive);
        // A train longer than the track: the leading end goes as near the buffer as it may.
        goal = Assert.Single(OrderGoals.OnTrack(world.Graph, 2, trainLength: 900));
        Assert.Equal(new TrackPosition(2, 600 - OrderGoals.BufferMargin), goal.Position);
    }

    [Fact]
    public void GoingToATrackBringsTheWholeTrainOnClearOfTheSwitch()
    {
        var (world, j) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(OrderGoals.OnTrack(world.Graph, 2, train.Length)) { Label = "siding" });
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.Equal(1, world.Selected[j]);
        // Both ends on the siding, the rear clear of the points.
        Assert.Equal(2, train.EndA.Track);
        Assert.Equal(2, train.EndB.Track);
        Assert.True(Math.Min(train.EndA.Offset, train.EndB.Offset) > 10, $"rear at {train.EndB}");
    }

    [Fact]
    public void AThroughPlatformCentersTheTrainFromEitherDirection()
    {
        var graph = ThroughPlatform().Graph;
        var order = OrderGoals.PlatformStop(graph, 1, 0, 600, 110, 80, "City");
        Assert.Equal(WaypointAction.Stop, order.Action);
        Assert.Equal("City", order.Label);
        Assert.Equal(Arrival.Any, order.Arrival);
        Assert.False(order.ArrivalRequired);
        Assert.Equal(2, order.Goals.Count);
        Assert.Equal(355, order.Goals.Single(g => g.Arrive == TrackDirection.Forward).Position.Offset);
        Assert.Equal(245, order.Goals.Single(g => g.Arrive == TrackDirection.Backward).Position.Offset);
    }

    private static FakeWorld ThroughPlatform()
    {
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(400, new MapPoint(-400, 0), new MapPoint(0, 0));
        var platform = b.AddTrack(600, new MapPoint(0, 0), new MapPoint(600, 0));
        var east = b.AddTrack(400, new MapPoint(600, 0), new MapPoint(1000, 0));
        b.Join(west, TrackEnd.End, platform, TrackEnd.Start);
        b.Join(platform, TrackEnd.End, east, TrackEnd.Start);
        return new FakeWorld(b.Build());
    }

    [Theory]
    [InlineData(0, TrackDirection.Forward, ConsistEnd.A, 270)]
    [InlineData(2, TrackDirection.Backward, ConsistEnd.A, 130)]
    [InlineData(0, TrackDirection.Forward, ConsistEnd.B, 240)]
    [InlineData(2, TrackDirection.Backward, ConsistEnd.B, 160)]
    public void ShortRuralPlatformStopsTheCoachesWithinTheMarkedSegment(int start, TrackDirection direction, ConsistEnd loco, double goal)
    {
        var world = ThroughPlatform();
        var train = new NetworkTrain(world, new TrackPosition(start, 200), direction, 110);
        var engineer = new Engineer();
        var order = OrderGoals.PlatformStop(world.Graph, 1, 150, 250, train.Length, 80, "Rural");
        engineer.GoTo(order);
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0, state: s =>
        {
            s.LocoEnd = loco;
            return s;
        });
        Assert.Equal(OrderOutcome.Done, order.Outcome);
        Assert.Equal(new TrackPosition(1, goal), order.Position);
        Assert.Equal(1, train.EndA.Track);
        Assert.Equal(1, train.EndB.Track);
        // Only the locomotive can extend past the platform.
        Assert.InRange(train.EndA.Offset - (loco == ConsistEnd.A ? (int)direction * 30 : 0), 150, 250);
        Assert.InRange(train.EndB.Offset + (loco == ConsistEnd.B ? (int)direction * 30 : 0), 150, 250);
    }

    [Fact]
    public void AtTheBufferTheCoachesCanLeadButMustHaveRoomToStop()
    {
        var (world, _) = Wye();
        var order = OrderGoals.PlatformStop(world.Graph, 2, 516, 600, 110, 80, "Terminus");
        var goal = Assert.Single(order.Goals);
        Assert.Equal(Arrival.CarsFirst, goal.RequiredArrival);
        Assert.Equal(TrackDirection.Forward, goal.Arrive);
        Assert.Equal(600 - OrderGoals.BufferMargin, goal.Position.Offset);
        Assert.Null(OrderGoals.PlatformStop(world.Graph, 2, 517, 600, 110, 80, "Terminus"));
    }

    [Theory]
    [InlineData(-1, 0, 100, 110, 80)]
    [InlineData(1, -1, 100, 110, 80)]
    [InlineData(1, 300, 200, 110, 80)]
    [InlineData(1, 0, 601, 110, 80)]
    [InlineData(1, 0, 100, 80, 90)]
    [InlineData(1, 0, 100, 80, 0)]
    [InlineData(1, 0, double.NaN, 80, 60)]
    public void InvalidPlatformDataGivesNoOrder(int track, double lower, double upper, double train, double coaches)
    {
        Assert.Null(OrderGoals.PlatformStop(ThroughPlatform().Graph, track, lower, upper, train, coaches, "Platform"));
    }

    [Fact]
    public void PickingUpACutCouplesFromTheEndItCanReach()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        // Four cars standing 300-360 m up the diverging branch; their far end faces the buffer stop.
        world.Occupancy.Add(2, new OccupiedSpan(300, 360, owner: 9));
        var ends = new[]
        {
            new CutEnd(new TrackPosition(2, 300), TrackDirection.Backward),
            new CutEnd(new TrackPosition(2, 360), TrackDirection.Forward),
        };
        var engineer = new Engineer();
        var waypoint = new Waypoint(OrderGoals.ToCouple(world.Graph, ends, world.SelectedBranch), WaypointAction.Couple);
        engineer.GoTo(waypoint);
        var coupled = false;
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0, onOutput: output =>
        {
            if (coupled || output.CoupleAt != ConsistEnd.A)
                return;
            if (train.EndA.Track == 2 && 300 - train.EndA.Offset <= 1.5)
            {
                coupled = true;
                world.Occupancy.Clear();
                train.CoupleOn(ConsistEnd.A, 60, 4);
            }
        });
        Assert.True(coupled);
        Assert.Empty(engineer.Queue);
        Assert.Equal(10, train.CarCount);
        // It took the near end: the goal short of it, arriving up the branch.
        Assert.Equal(new TrackPosition(2, 300 - OrderGoals.ShortOfCut), waypoint.Position);
        Assert.Equal(TrackDirection.Forward, waypoint.Goal.Arrive);
    }

    [Fact]
    public void ACutIsCoupledOnTheEndThatLeadsItToItsDestination()
    {
        var (world, _) = Wye();
        // Cars on the stem, 300-360 m east of the switch.
        var west = new CutEnd(new TrackPosition(0, 300), TrackDirection.Backward);
        var east = new CutEnd(new TrackPosition(0, 360), TrackDirection.Forward);
        // Bound beyond the switch: the west end leads.
        Assert.Equal(0, OrderGoals.EndToward(world.Router, west, east, 80, new TrackPosition(1, 300)));
        Assert.Equal(1, OrderGoals.EndToward(world.Router, east, west, 80, new TrackPosition(1, 300)));
        // Bound for the stem's far end: the east end does.
        Assert.Equal(1, OrderGoals.EndToward(world.Router, west, east, 80, new TrackPosition(0, 550)));
    }

    [Fact]
    public void AnEndThatCanOnlyBeReachedThroughTheCutGivesWayToTheOther()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        // Cars 300-360 m up the diverging branch: their far end faces the buffer stop, past them.
        world.Occupancy.Add(2, new OccupiedSpan(300, 360, owner: 9));
        var ends = new[]
        {
            new CutEnd(new TrackPosition(2, 300), TrackDirection.Backward),
            new CutEnd(new TrackPosition(2, 360), TrackDirection.Forward),
        };
        var goals = OrderGoals.ToCouple(world.Graph, ends, preferred: 1, new[] { "near", "far" }, world.SelectedBranch);
        var waypoint = new Waypoint(goals, WaypointAction.Couple) { Label = "the cut" };
        var engineer = new Engineer();
        engineer.GoTo(waypoint);
        engineer.Tick(0.2, train.State(), world);
        Assert.NotNull(engineer.Route);
        Assert.Equal(new TrackPosition(2, 300 - OrderGoals.ShortOfCut), waypoint.Position);
        Assert.Contains("coupling on the near end: the far end can't be reached", engineer.Note);
    }

    [Fact]
    public void TheFarEndOfACutIsReachedTheLongWayRoundNotThroughIt()
    {
        // A loop: west, then a 250 m and a 400 m way side by side, then east (200 m, a buffer stop beyond).
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(100, new MapPoint(-100, 0), new MapPoint(0, 0));
        var longWay = b.AddTrack(400, new MapPoint(0, 0), new MapPoint(200, 0));
        var shortWay = b.AddTrack(250, new MapPoint(0, 0), new MapPoint(200, 0));
        var east = b.AddTrack(200, new MapPoint(200, 0), new MapPoint(400, 0));
        b.AddJunction(west, TrackEnd.End, new[] { (longWay, TrackEnd.Start), (shortWay, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (longWay, TrackEnd.End), (shortWay, TrackEnd.End) }, new MapPoint(200, 0));
        var world = new FakeWorld(b.Build());
        var train = new NetworkTrain(world, new TrackPosition(west, 90), TrackDirection.Forward, 20);
        world.Occupancy.Add(shortWay, new OccupiedSpan(100, 140, owner: 9));
        var ends = new[]
        {
            new CutEnd(new TrackPosition(shortWay, 100), TrackDirection.Backward),
            new CutEnd(new TrackPosition(shortWay, 140), TrackDirection.Forward),
        };
        var waypoint = new Waypoint(OrderGoals.ToCouple(world.Graph, ends, preferred: 1, new[] { "west", "east" }, world.SelectedBranch), WaypointAction.Couple);
        var engineer = new Engineer();
        engineer.GoTo(waypoint);
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(new TrackPosition(shortWay, 140 + OrderGoals.ShortOfCut), waypoint.Position);
        Assert.Null(engineer.Note);
        var route = engineer.Route!;
        // Round by the long way, reversing on the east track, never across the cars.
        Assert.Contains(route.Legs[0].Pieces, p => p.Track == longWay);
        for (var l = 0; l < route.Legs.Count - 1; l++)
            Assert.DoesNotContain(route.Legs[l].Pieces, p => p.Track == shortWay);
    }

    [Fact]
    public void CarsGoFirstIntoADeadEndTrackByDefault()
    {
        var (world, _) = Wye();
        var waypoint = OrderGoals.ToTrack(world.Graph, 2, trainLength: 80, label: "siding");
        Assert.True(waypoint.IntoDeadEnd);
        Assert.Equal(Arrival.CarsFirstIntoDeadEnd, waypoint.Arrival);
        var train = new TrainState { CarCount = 4, LocoEnd = ConsistEnd.A, LocoFront = ConsistEnd.A };
        Assert.Equal(ConsistEnd.B, Engineer.Leader(waypoint.Arrival, train, waypoint.IntoDeadEnd));
        // Through tracks, and a loco running light, go either way.
        Assert.Null(Engineer.Leader(Arrival.CarsFirstIntoDeadEnd, train, intoDeadEnd: false));
        var light = new TrainState { CarCount = 1, LocoEnd = ConsistEnd.A, LocoFront = ConsistEnd.A };
        Assert.Null(Engineer.Leader(Arrival.CarsFirstIntoDeadEnd, light, intoDeadEnd: true));
    }

    [Fact]
    public void OfSeveralGoalsTheCheapestIsTaken()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var far = new WaypointGoal(new TrackPosition(1, 550));
        var near = new WaypointGoal(new TrackPosition(0, 450));
        var waypoint = new Waypoint(new[] { far, near });
        var engineer = new Engineer();
        engineer.GoTo(waypoint);
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(near.Position, waypoint.Position);
        Assert.NotNull(engineer.Route);
        Assert.Equal(0, engineer.Route!.Reversals);
    }

    [Fact]
    public void ATrackOrderQueuedBehindAPickupStopsForTheLongerTrain()
    {
        var (world, _) = Wye();
        var waypoint = OrderGoals.ToTrack(world.Graph, 2, trainLength: 20, label: "siding");
        Assert.Equal(new TrackPosition(2, 35), waypoint.Position);
        // By the time it starts the train has picked up cars: 140 m long.
        waypoint.Resize(new TrainState { Length = 140 });
        Assert.Equal(new TrackPosition(2, 155), waypoint.Position);
    }
}
