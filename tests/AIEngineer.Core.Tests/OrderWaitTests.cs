using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class OrderWaitTests
{
    private readonly FakeWorld world;
    private readonly Engineer engineer = new();
    private TrainState state = new()
    {
        Owner = 1, OnTrack = true, CanMove = true, Controls = new ControlCapabilities { HasTrainBrake = true },
    };

    public OrderWaitTests()
    {
        var tracks = new TrackGraphBuilder();
        tracks.AddTrack(600, new MapPoint(0, 0), new MapPoint(600, 0));
        world = new FakeWorld(tracks.Build());
    }

    [Fact]
    public void DelayStartsWhenStoppedAndFreezesOnHold()
    {
        var wait = OrderWait.Duration(30).Order();
        engineer.Enqueue(wait);
        state.SpeedTowardA = 2;
        engineer.Tick(40, state, world);
        state.SpeedTowardA = 0;
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
        Assert.True(engineer.Pause());
        engineer.Tick(60, state, world);
        Assert.True(engineer.TryResume(state, world));
        engineer.Tick(29, state, world);
        Assert.Same(wait, Assert.Single(engineer.Queue));
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.Done, wait.Outcome);
    }

    [Fact]
    public void ClearanceRequiresCompleteScanAndIgnoresOwnConsist()
    {
        var order = OrderWait.Clearance(0, "Y1").Order();
        engineer.Enqueue(order);
        world.Occupancy.Add(0, new OccupiedSpan(12, 30, 2));
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
        var next = world.Occupancy.BeginScan();
        next.Add(0, new OccupiedSpan(12, 30, state.Owner));
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.None, order.Outcome);
        world.Occupancy.CommitScan();
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.Done, order.Outcome);
        engineer.Enqueue(OrderWait.Clearance(-1, "unknown").Order());
        engineer.Tick(1, state, world);
        Assert.Single(engineer.Queue);
    }

    [Fact]
    public void ManualWaitPreservesTailAndCancellationDiscardsOnlyItsOwnOrder()
    {
        var manual = OrderWait.Player();
        var first = manual.Order();
        var timed = OrderWait.Duration(300).Order();
        var tail = OrderWait.Player().Order();
        engineer.Enqueue(first);
        engineer.Enqueue(timed);
        engineer.Enqueue(tail);
        var held = engineer.Tick(100, state, world);
        Assert.Equal(0, held.Controls.Throttle);
        Assert.Null(held.Toward);
        Assert.Null(engineer.Route);
        Assert.Equal(3, engineer.Queue.Count);
        manual.Release();
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.Done, first.Outcome);
        engineer.Tick(1, state, world);
        engineer.RemoveAt(0);
        engineer.Tick(1, state, world);
        Assert.Same(tail, Assert.Single(engineer.Queue));
        Assert.Equal(OrderOutcome.None, timed.Outcome);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
    }

    [Theory]
    [InlineData(WaitKind.Empty)]
    [InlineData(WaitKind.Loaded)]
    [InlineData(WaitKind.Coupled)]
    public void CarConditionsObserveLiveStateOnlyAtRest(WaitKind kind)
    {
        var calls = 0;
        var ready = false;
        var wait = OrderWait.Car(kind, "C-1", () => { calls++; return ready; }).Order();
        engineer.Enqueue(wait);
        state.SpeedTowardA = -2;
        engineer.Tick(1, state, world);
        Assert.Equal(0, calls);
        state.SpeedTowardA = 0;
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.None, wait.Outcome);
        ready = true;
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.Done, wait.Outcome);
    }

    [Fact]
    public void UnknownOrLowSandCannotRelease()
    {
        engineer.Enqueue(OrderWait.Sand().Order());
        engineer.Tick(1, state, world);
        Assert.Single(engineer.Queue);
        state.SandLevel = 0.49;
        engineer.Tick(1, state, world);
        Assert.Single(engineer.Queue);
        state.SandLevel = 0.5;
        engineer.Tick(1, state, world);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void CrewWaitBindsToSpecificOrderAndRejectsIndirectCycles()
    {
        var b = new Engineer();
        var c = new Engineer();
        Assert.Null(OrderWait.AfterCrew(engineer, c, "C"));
        var release = OrderWait.Player();
        c.Enqueue(release.Order());
        b.Enqueue(OrderWait.AfterCrew(b, c, "C").Order());
        engineer.Enqueue(OrderWait.AfterCrew(engineer, b, "B").Order());
        Assert.Null(OrderWait.AfterCrew(c, engineer, "A"));
        Assert.Null(OrderWait.AfterCrew(c, c, "C"));
        c.Enqueue(OrderWait.Player().Order());
        b.Tick(1, state, world);
        Assert.Single(b.Queue);
        release.Release();
        c.Tick(1, state, world);
        Assert.Single(c.Queue);
        b.Tick(1, state, world);
        engineer.Tick(1, state, world);
        Assert.Empty(engineer.Queue);
    }

    [Theory]
    [InlineData(OrderOutcome.None)]
    [InlineData(OrderOutcome.NotCoupled)]
    public void CanceledOrFailedTargetDoesNotSilentlyRelease(OrderOutcome outcome)
    {
        var other = new Engineer();
        var target = OrderWait.Player().Order();
        other.Enqueue(target);
        engineer.Enqueue(OrderWait.AfterCrew(engineer, other, "B").Order());
        target.Outcome = outcome;
        other.ClearQueue();
        other.Enqueue(OrderWait.Player().Order());
        engineer.Tick(1, state, world);
        Assert.Single(engineer.Queue);
        Assert.Contains("canceled or failed", engineer.Status);
        Assert.Equal(EngineerReason.WaitImpossible, engineer.Reason);
        Assert.NotNull(OrderWait.AfterCrew(other, engineer, "A"));
        engineer.CancelOrders();
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void AWaitForACarThatIsGoneSaysSoAndStillTakesARelease()
    {
        var gone = false;
        var order = OrderWait.Car(WaitKind.Loaded, "C-1", () => false, () => gone).Order();
        engineer.Enqueue(order);
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
        gone = true;
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.WaitImpossible, engineer.Reason);
        Assert.Contains("gone", engineer.Status);
        order.WaitCondition!.Release();
        engineer.Tick(1, state, world);
        Assert.Equal(OrderOutcome.Done, order.Outcome);
    }

    [Fact]
    public void OnlyAWaitForThePlayerLetsTheEngineBeShutDown()
    {
        state.CanMove = false;
        var manual = OrderWait.Player();
        engineer.Enqueue(manual.Order());
        engineer.Enqueue(OrderWait.Clearance(0, "Y1").Order());
        Assert.True(engineer.AwaitsRelease);
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.ScheduledWait, engineer.Reason);
        manual.Release();
        Assert.False(engineer.AwaitsRelease);
        engineer.Tick(1, state, world);
        Assert.Equal(EngineerReason.NoPower, engineer.Reason);
        Assert.Equal(2, engineer.Queue.Count);
    }

    [Theory]
    [InlineData(-0.02, 1)]
    [InlineData(0, 0.5)]
    public void ALongWaitOnSlowAirSetsTheTrainBrake(double rise, double brake)
    {
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };
        state.RiseTowardA = rise;
        engineer.Enqueue(OrderWait.Player().Order());
        var output = engineer.Tick(1, state, world);
        Assert.Equal(brake, output.Controls.TrainBrake);
        Assert.Equal(1, output.Controls.LocoBrake);
    }

    [Fact]
    public void ALongWaitIsHeldAsFirmlyWithItsEngineOff()
    {
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };
        state.RiseTowardA = -0.02;
        state.CanMove = false;
        engineer.Enqueue(OrderWait.Duration(600).Order());
        var output = engineer.Tick(1, state, world);
        Assert.Equal(1, output.Controls.TrainBrake);
        Assert.Equal(1, output.Controls.LocoBrake);
    }

    [Fact]
    public void ALongWaitIsHeldAsFirmlyUnderAnotherHold()
    {
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };
        state.RiseTowardA = -0.02;
        engineer.Enqueue(OrderWait.Player().Order());
        engineer.Holding = "Raising steam: 3.0 of 7 bar";
        var output = engineer.Tick(1, state, world);
        Assert.Equal(1, output.Controls.TrainBrake);
        Assert.Equal(1, output.Controls.LocoBrake);
    }

    [Fact]
    public void AShortWaitOnSlowAirKeepsTheAirCharged()
    {
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };
        engineer.Enqueue(OrderWait.Duration(30).Order());
        Assert.Equal(0, engineer.Tick(1, state, world).Controls.TrainBrake);
    }
}
