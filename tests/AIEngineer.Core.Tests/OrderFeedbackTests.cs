using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class OrderFeedbackTests
{
    [Theory]
    [InlineData(300, 0, true, Arrival.Any)]
    [InlineData(110, 0, true, Arrival.CarsFirst)]
    [InlineData(300, 1, true, Arrival.CarsFirst)]
    [InlineData(300, 0, false, Arrival.CarsFirst)]
    public void PullThroughRequiresRoomForTheEntireTrain(int length, int occupied, bool through, Arrival expected)
    {
        var b = new TrackGraphBuilder();
        var start = b.AddTrack(300, default, default);
        var destination = b.AddTrack(length, default, default);
        b.Join(start, TrackEnd.End, destination, TrackEnd.Start);
        if (through)
            b.Join(destination, TrackEnd.End, b.AddTrack(300, default, default), TrackEnd.Start);
        var graph = b.Build();
        var arrival = OrderGoals.SetOutArrival(graph, destination, 100, occupied);
        Assert.Equal(expected, arrival);
        if (arrival != Arrival.Any)
            return;
        var train = new TrainState
        {
            EndA = new TrackPosition(start, 250), OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(start, 150), OutwardB = TrackDirection.Backward,
            Length = 100, LocoEnd = ConsistEnd.A,
        };
        var order = new Waypoint(OrderGoals.SpotOn(graph, destination, 80, Array.Empty<OccupiedSpan>()), WaypointAction.Uncouple);
        var plan = RoutePlanner.Plan(order, train, new FakeWorld(graph), Engineer.Leader(arrival, train));
        Assert.Equal(ConsistEnd.A, Assert.Single(plan.Route.Legs).Leader);
        Assert.Equal(0, plan.Route.Reversals);
    }

    [Fact]
    public void UnreachableOrderExplainsTheFirstFailureWithoutRepeatingOnRetry()
    {
        var b = new TrackGraphBuilder();
        b.AddTrack(300, default, default);
        b.AddTrack(300, default, default);
        var world = new FakeWorld(b.Build());
        var train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 20);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(1, 100)));
        engineer.Tick(0.2, train.State(), world);
        Assert.Contains("No route", engineer.Note);
        engineer.Note = null;
        engineer.Tick(30, train.State(), world);
        Assert.Null(engineer.Note);
    }
}
