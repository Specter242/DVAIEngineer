using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class OrderContinuityTests
{
    private static FakeWorld Siding()
    {
        var b = new TrackGraphBuilder();
        int Track(double a, double z) => b.AddTrack(Math.Abs(z - a), new MapPoint(a, 0), new MapPoint(z, 0));
        var lead = Track(-700, 0);
        var siding = Track(0, 800);
        var other = Track(0, 300);
        b.AddJunction(lead, TrackEnd.End, new[] { (siding, TrackEnd.Start), (other, TrackEnd.Start) }, new MapPoint(0, 0));
        return new FakeWorld(b.Build());
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(-1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(-1, true, false)]
    [InlineData(1, true, true)]
    [InlineData(-1, true, true)]
    public void QueuedPickupsContinueAlongTheSameTrack(int sign, bool planned, bool requireCarsFirst)
    {
        var world = Siding();
        var direction = (TrackDirection)sign;
        TrackPosition At(double d) => new(1, sign > 0 ? d : 800 - d);
        var train = new NetworkTrain(world, At(120), direction, 20) { CarCount = 1 };
        var engineer = new Engineer();
        var positions = new[] { 200.0, 237.0, 273.0, 318.0, 400.0 };
        var taken = 0;
        void Scan()
        {
            world.Occupancy.Clear();
            for (int i = taken; i < positions.Length; i++)
                world.Occupancy.Add(1, new OccupiedSpan(At(positions[i]).Offset, At(positions[i] + 30).Offset, 10 + i));
        }
        Scan();
        for (int i = 0; i < positions.Length; i++)
        {
            var d = positions[i];
            var ends = new[] { new CutEnd(At(d), direction.Reverse()), new CutEnd(At(d + 30), direction) };
            var label = $"Cut {i}";
            engineer.Enqueue(planned
                ? OrderGoals.PickUpEnd(world.Graph, ends[0], 10 + i, world.SelectedBranch,
                    i == 0 ? Arrival.BackFirst : Arrival.CarsFirst, label, requireCarsFirst && i > 0, null)
                : OrderGoals.PickUp(world.Graph, ends, 10 + i, 0, new[] { "near", "far" },
                    world.SelectedBranch, Arrival.BackFirst, label));
        }
        Drive.Run(engineer, train, world, maxSeconds: 240, until: () => engineer.Queue.Count == 0,
            state: s => { s.LocoEnd = ConsistEnd.B; s.LocoFront = ConsistEnd.B; return s; },
            onOutput: o =>
            {
                Assert.Equal(1, train.EndA.Track);
                Assert.Equal(1, train.EndB.Track);
                Assert.True(train.SpeedTowardA >= -0.1, engineer.Status);
                if (engineer.Route != null)
                    Assert.Equal(0, engineer.Route.Reversals);
                if (!o.CoupleAt.HasValue)
                    return;
                Assert.Equal(ConsistEnd.A, o.CoupleAt);
                Assert.InRange(Math.Abs(train.EndA.Offset - At(positions[taken]).Offset), 0, Engineer.CoupleReach);
                Assert.Equal(10 + taken, o.CoupleOwner);
                // Close the coupler gap so the next approach starts at the actual end of the cut.
                train.Move(sign * (At(positions[taken]).Offset - train.EndA.Offset));
                train.CoupleOn(ConsistEnd.A, 30, 2);
                taken++;
                Scan();
            });
        Assert.Equal(positions.Length, taken);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void OvershootingThePickupSearchDoesNotConfirmACoupling()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(1, 300), WaypointAction.Couple);
        engineer.GoTo(order);
        engineer.Tick(0.2, train.State(), world);
        train.Move(Assert.Single(engineer.Route!.Legs).Length + 6);
        Drive.Run(engineer, train, world, maxSeconds: 5, until: () => engineer.Queue.Count == 0);
        Assert.Equal(OrderOutcome.NotCoupled, order.Outcome);
    }

    [Fact]
    public void HandBackDuringACutCannotReplayItWithTheNextOrder()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(train.EndA, WaypointAction.Uncouple) { Here = true });
        Assert.NotNull(engineer.Tick(0.2, train.State(), world).Cut);
        train.CarCount--;
        engineer.SetOff();
        var next = new Waypoint(new TrackPosition(1, 250));
        engineer.Enqueue(next);
        Assert.Same(next, Assert.Single(engineer.Queue));
        Assert.Null(engineer.Tick(0.2, train.State(), world).Cut);
    }

    [Fact]
    public void ABlockerOnTheApproachIsNotTheCutAtTheDestination()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(1, 300), WaypointAction.Uncouple);
        world.Occupancy.Add(1, new OccupiedSpan(280, 320, 10));
        engineer.GoTo(order);
        engineer.Tick(0.2, train.State(), world);
        world.Occupancy.Add(0, new OccupiedSpan(400, 440, 11));
        Drive.Run(engineer, train, world, maxSeconds: 160, onOutput: o => Assert.Null(o.Cut));
        Assert.Equal(OrderOutcome.None, order.Outcome);
        Assert.Equal(0, train.EndA.Track);
    }

    [Fact]
    public void CarsAddedAtTheRearDoNotCompleteAPickupAhead()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(1, 600), WaypointAction.Couple);
        world.Occupancy.Add(1, new OccupiedSpan(610, 630, 10));
        engineer.GoTo(order);
        engineer.Tick(0.2, train.State(), world);
        train.CoupleOn(ConsistEnd.B, 12, 1);
        engineer.Tick(0.2, train.State(), world);
        Assert.NotEqual(OrderOutcome.Done, order.Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovingOrUnrelatedCarsAreNotPickupTargets(bool moving)
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(1, 300), WaypointAction.Couple) { PickupOwner = moving ? null : 10 };
        world.Occupancy.Add(1, new OccupiedSpan(310, 330, 11));
        if (moving)
            world.Occupancy.MarkMoving(11);
        engineer.GoTo(order);
        Drive.Run(engineer, train, world, maxSeconds: 120, onOutput: o => Assert.Null(o.CoupleAt));
        Assert.True(train.EndA.Offset < 310);
        Assert.NotEqual(OrderOutcome.Done, order.Outcome);
    }

    [Fact]
    public void AnUnconfirmedCutDoesNotReportSuccess()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(train.EndA, WaypointAction.Uncouple) { Here = true, DoneNote = "Delivered" };
        engineer.GoTo(order);
        Drive.Run(engineer, train, world, maxSeconds: 10, until: () => engineer.Queue.Count == 0);
        Assert.Equal(OrderOutcome.NothingCut, order.Outcome);
        Assert.NotEqual("Delivered", engineer.Note);
    }

    [Fact]
    public void UndoOfAnAppendNeverReplaysACompletedCut()
    {
        var world = Siding();
        var train = new NetworkTrain(world, new TrackPosition(1, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        var leave = new Waypoint(new TrackPosition(1, 400), WaypointAction.Uncouple);
        var stop = new Waypoint(new TrackPosition(1, 600));
        engineer.GoTo(leave);
        engineer.Enqueue(stop);
        var cuts = 0;
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 1, onOutput: o =>
        {
            if (!o.Cut.HasValue)
                return;
            cuts++;
            train.CarCount--;
            Assert.False(engineer.CanUndo(leave, true));
        });
        Assert.Equal(OrderOutcome.Done, leave.Outcome);
        Assert.True(engineer.Undo(stop, null));
        Assert.False(engineer.Undo(stop, null));
        Assert.Empty(engineer.Queue);
        Drive.Run(engineer, train, world, maxSeconds: 10, onOutput: o => cuts += o.Cut.HasValue ? 1 : 0);
        Assert.Equal(1, cuts);
    }

    [Fact]
    public void UndoOfAReplacementExpiresOnTakeoverOrAnotherCommand()
    {
        var engineer = new Engineer();
        var first = new Waypoint(new TrackPosition(1, 100));
        var next = new Waypoint(new TrackPosition(1, 200));
        engineer.GoTo(next);
        Assert.True(engineer.Undo(next, new[] { first }));
        Assert.Same(first, Assert.Single(engineer.Queue));
        engineer.GoTo(next);
        engineer.SetOff();
        Assert.False(engineer.Undo(next, new[] { first }));
        engineer.GoTo(next);
        engineer.Enqueue(new Waypoint(new TrackPosition(1, 300)));
        Assert.False(engineer.Undo(next, new[] { first }));
    }

    [Fact]
    public void OrdersAppendedDuringAPlanningOrWarehouseGapWaitForTheRun()
    {
        var engineer = new Engineer();
        engineer.SetWaypoints();
        var later = new DeferredOrders();
        var first = new Waypoint(new TrackPosition(1, 200));
        var second = new Waypoint(new TrackPosition(1, 250));
        later.Append(engineer, first);
        later.Append(engineer, second);
        Assert.True(later.AtHead(engineer));
        var move = new Waypoint(new TrackPosition(1, 100));
        later.InsertBefore(engineer, move);
        Assert.False(later.AtHead(engineer));
        Assert.Equal(new[] { move, first, second }, engineer.Queue);
        engineer.RemoveAt(0);
        Assert.True(later.AtHead(engineer));
        engineer.RemoveAt(0);
        Assert.True(later.AtHead(engineer));
        engineer.GoTo(move);
        Assert.False(later.AtHead(engineer));
    }
}
