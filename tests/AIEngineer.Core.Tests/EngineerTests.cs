using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class EngineerTests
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
    public void StopGradeUsesTheLastTrainLengthAcrossBothTrackDirections()
    {
        var b = new TrackGraphBuilder();
        b.AddTrack(300, new MapPoint(0, 0), new MapPoint(300, 0), grades: new[] { 0.0, 0.0, -0.03 });
        b.AddTrack(200, new MapPoint(500, 0), new MapPoint(300, 0), grades: new[] { -0.02, 0.01 });
        var graph = b.Build();
        var leg = new RouteLeg(new[] { new RoutePiece(0, 50, 300), new RoutePiece(1, 200, 0) }, null, ConsistEnd.A, false);
        Assert.Equal(0, Engineer.StopDescent(graph, leg, 140, 100));
        Assert.Equal(0.03, Engineer.StopDescent(graph, leg, 240, 80), 6);
        Assert.Equal(0.02, Engineer.StopDescent(graph, leg, 325, 150), 6);
        Assert.Equal(0, Engineer.StopDescent(graph, leg, 450, 90));
    }

    [Theory]
    [InlineData(0, true, LinePower.NoVoltage)]
    [InlineData(float.NaN, true, LinePower.NoVoltage)]
    [InlineData(float.PositiveInfinity, true, LinePower.NoVoltage)]
    [InlineData(1, false, LinePower.BreakerOpen)]
    [InlineData(1, true, LinePower.Live)]
    [InlineData(1500, true, LinePower.Live)]
    public void OverheadSupplyUsesDeliveredVoltageAndBreaker(float voltage, bool closed, LinePower expected) =>
        Assert.Equal(expected, OverheadSupply.Read(voltage, closed));

    [Fact]
    public void OnlyKnownLinkedElectricalSectionsCanSupplyTheLead()
    {
        Assert.Equal(LinePower.Live, LinePower.NoVoltage.WithPartner(LinePower.Live));
        Assert.Equal(LinePower.NoVoltage, LinePower.NoVoltage.WithPartner(LinePower.Unknown));
        Assert.Equal(LinePower.Unknown, LinePower.Unknown.WithPartner(LinePower.NoVoltage));
        var conventional = new TrainState { CanMove = false, SpeedTowardA = 4 };
        conventional.CheckSupply();
        Assert.False(conventional.CanMove);
        Assert.False(conventional.PowerCut);
    }

    [Theory]
    [InlineData(LinePower.NoVoltage, "pantograph")]
    [InlineData(LinePower.BreakerOpen, "breaker")]
    public void UnpoweredElectricWaitsOnBrakesAndKeepsItsOrder(LinePower supply, string hint)
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 250), TrackDirection.Forward, 40);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(0, 450));
        engineer.GoTo(order);
        var state = train.State();
        state.Supply = supply;
        state.CheckSupply();
        for (var i = 0; i < 1000; i++)
        {
            var output = engineer.Tick(0.2, state, world);
            Assert.Equal(0, output.Controls.Throttle);
            Assert.True(output.Controls.LocoBrake > 0 || output.Controls.TrainBrake > 0);
        }
        Assert.Equal(EngineerReason.NoPower, engineer.Reason);
        Assert.Contains(hint, engineer.Status);
        Assert.Same(order, Assert.Single(engineer.Queue));
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.InRange(train.EndA.Offset, 445, 455);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public void MovingElectricCoastsAcrossGapAndKeepsOverspeedBraking(double speed)
    {
        var (world, _) = Wye();
        var state = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Forward, 40).State();
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 5);
        state.CanMove = false;
        state.SpeedTowardA = speed;
        state.Supply = LinePower.NoVoltage;
        state.CheckSupply();
        Assert.True(state.CanMove);
        Assert.True(state.PowerCut);
        var output = engineer.Tick(0.2, state, world);
        Assert.NotEqual(EngineerReason.NoPower, engineer.Reason);
        Assert.Equal(0, output.Controls.Throttle);
        if (speed > 5)
            Assert.True(output.Controls.TrainBrake + output.Controls.LocoBrake + output.Controls.DynamicBrake > 0);
    }

    [Fact]
    public void ShuttleRotatesStopsAndFinishesTheQueueWhenDisabled()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 250), TrackDirection.Forward, 40);
        var engineer = new Engineer();
        var a = new Waypoint(new TrackPosition(0, 450));
        var b = new Waypoint(new TrackPosition(0, 100));
        engineer.GoTo(a);
        Assert.False(engineer.CanRepeatStops);
        engineer.Enqueue(b);
        engineer.SetRepeatStops(true);
        foreach (var next in new[] { b, a, b })
        {
            Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0 || engineer.Queue[0] == next);
            Assert.Equal(2, engineer.Queue.Count);
            Assert.Same(next, engineer.Queue[0]);
        }
        engineer.SetRepeatStops(false);
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void EditingTheShuttleStopsRepetitionAndNeverRepeatsCuts()
    {
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(0, 50)));
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 250)));
        engineer.SetRepeatStops(true);
        Assert.True(engineer.RepeatStops);
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 300), WaypointAction.Uncouple));
        Assert.False(engineer.RepeatStops);
        Assert.False(engineer.CanRepeatStops);
    }

    [Theory]
    [InlineData(0.08, false)]
    [InlineData(-0.08, false)]
    [InlineData(0.08, true)]
    public void HoldFinishesASnowGradeStopOnlyWithoutSlide(double speed, bool sliding)
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 5);
        Assert.True(engineer.Pause());
        var state = train.State();
        state.SpeedTowardA = speed;
        state.RiseTowardA = -Math.Sign(speed) * 0.025;
        state.RailAdhesion = 0.25;
        state.WheelSliding = sliding;
        state.Controls = new ControlCapabilities { HasTrainBrake = true };
        var stop = engineer.Tick(0.2, state, world);
        Assert.Equal(0, stop.Controls.Throttle);
        Assert.Equal(!sliding, stop.Controls.FinishGradeStop);
        Assert.False(engineer.TryResume(state, world));
    }

    [Theory]
    [InlineData(0.3, false, false)]
    [InlineData(-0.5, false, false)]
    [InlineData(0.5, true, false)]
    [InlineData(0.5, true, true)]
    [InlineData(18, false, false)]
    [InlineData(18, true, false)]
    [InlineData(18, true, true)]
    public void FreshHoldBrakesAtCreepAndStartsWithServiceAtSpeed(double speed, bool slowAir, bool shortCut)
    {
        var (world, _) = Wye();
        var state = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80).State();
        state.SpeedTowardA = speed;
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = slowAir };
        state.LocoMassShare = shortCut ? 0.8 : 0.1;
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 20);
        Assert.True(engineer.Pause());
        var controls = engineer.Tick(0.2, state, world).Controls;
        Assert.Equal(0, controls.Throttle);
        Assert.True(controls.TrainBrake > 0 || controls.LocoBrake > 0);
        if (shortCut)
            Assert.Equal(0, controls.TrainBrake);
        if (Math.Abs(speed) > 1)
        {
            Assert.True(controls.TrainBrake < 1 && controls.LocoBrake < 1);
            if (!shortCut)
                Assert.True(controls.TrainBrake > 0);
        }
    }

    [Fact]
    public void HoldKeepsWorkAndReplansAroundChangedTraffic()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 500), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        var order = new Waypoint(new TrackPosition(1, 300));
        engineer.GoTo(order);
        engineer.Tick(0.2, train.State(), world);
        Assert.NotNull(engineer.Route);
        Assert.True(engineer.Pause());
        Assert.False(engineer.Pause());
        train.SetSpeed(3);
        Assert.False(engineer.TryResume(train.State(), world));
        var state = train.State();
        state.RiseTowardA = -0.025;
        state.Controls = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };
        var held = engineer.Tick(0.2, state, world);
        Assert.Equal(0, held.Controls.Throttle);
        Assert.True(held.Controls.TrainBrake > 0 || held.Controls.LocoBrake > 0);
        Assert.Equal(EngineerReason.RequestedHold, engineer.Reason);
        state.SpeedTowardA = 0;
        var stopped = engineer.Tick(0.2, state, world);
        Assert.Equal(1, stopped.Controls.TrainBrake);
        Assert.Equal(1, stopped.Controls.LocoBrake);
        Assert.Null(held.Toward);
        train.SetSpeed(0);
        var next = world.Occupancy.BeginScan();
        Assert.False(engineer.TryResume(train.State(), world));
        next.Add(0, new OccupiedSpan(100, 160, 9));
        world.Occupancy.CommitScan();
        Assert.True(engineer.TryResume(train.State(), world));
        Assert.Null(engineer.Route);
        Drive.Run(engineer, train, world, maxSeconds: 10);
        Assert.Equal("No route to the waypoint", engineer.Status);
        Assert.Same(order, Assert.Single(engineer.Queue));
        world.Occupancy.Clear();
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void HeldYardMoveCountsTheDistanceRolledWhileStopping()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetYard(ConsistEnd.B, 120);
        engineer.Tick(0.2, train.State(), world);
        train.Move(-25);
        engineer.Tick(0.2, train.State(), world);
        Assert.True(engineer.Pause());
        train.Move(-5);
        engineer.Tick(0.2, train.State(), world);
        Assert.True(engineer.TryResume(train.State(), world));
        Assert.Equal(90, engineer.YardDistance, 4);
        Drive.Run(engineer, train, world, maxSeconds: 300);
        Assert.InRange(train.EndB.Offset, 99, 104);
    }

    [Theory]
    [InlineData(0, EngineerReason.None)]
    [InlineData(10, EngineerReason.ScheduledWait)]
    public void OnlyAnExplicitWaitCountsAsScheduledAfterACut(int wait, EngineerReason expected)
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(train.EndA, WaypointAction.Uncouple) { Here = true, CarCount = 1, WaitSeconds = wait });
        Assert.NotNull(engineer.Tick(0.2, train.State(), world).Cut);
        train.CarCount--;
        engineer.Tick(0.2, train.State(), world);
        Assert.Equal(expected, engineer.Reason);
    }

    [Fact]
    public void HeldCutIsNotRepeatedAndTheWaitClockStops()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(train.EndA, WaypointAction.Uncouple) { Here = true, CarCount = 1 });
        Assert.NotNull(engineer.Tick(0.2, train.State(), world).Cut);
        train.CarCount--;
        Assert.True(engineer.Pause());
        Assert.Null(engineer.Tick(600, train.State(), world).Cut);
        Assert.True(engineer.TryResume(train.State(), world));
        Assert.Null(engineer.Tick(0.2, train.State(), world).Cut);
        Assert.Single(engineer.Queue);
        Assert.Null(engineer.Tick(2, train.State(), world).Cut);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void HoldEndsOnCancellationOrManualTakeoverAndExcludesHelpers()
    {
        var engineer = new Engineer();
        Assert.False(engineer.Pause());
        engineer.SetHelper("Helping");
        Assert.False(engineer.Pause());
        engineer.GoTo(new Waypoint(new TrackPosition(1, 30)));
        Assert.True(engineer.Pause());
        engineer.CancelOrders();
        Assert.Equal(EngineerReason.None, engineer.Reason);
        Assert.Equal("Orders canceled", engineer.Status);
        Assert.False(engineer.Paused);
        Assert.Empty(engineer.Queue);
        engineer.SetRoad(ConsistEnd.A, 5);
        Assert.True(engineer.Pause());
        engineer.SetOff();
        Assert.False(engineer.Paused);
        Assert.Equal(EngineerMode.Off, engineer.Mode);
    }

    [Fact]
    public void ItRunsAFacingMoveIntoTheBranchAndStopsAtTheWaypoint()
    {
        var (world, j) = Wye();
        // On the stem, end A toward the switch.
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 300)) { Label = "siding" });
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.Equal(1, world.Selected[j]);
        Assert.Equal(2, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, 295, 300.5);
    }

    [Fact]
    public void ItMakesASwitchbackFromBranchToBranch()
    {
        var (world, j) = Wye();
        // On the straight branch, end A toward the switch; the waypoint is up the other branch.
        var train = new NetworkTrain(world, new TrackPosition(1, 150), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        var legs = new HashSet<int>();
        var time = Drive.Run(engineer, train, world, until: () =>
        {
            legs.Add(engineer.LegIndex);
            return engineer.Queue.Count == 0;
        });
        // 150 m to the switch, 95 m past it, back 95 m and 400 m up the branch: minutes, not seconds.
        Assert.InRange(time, 90, 900);
        Assert.Contains(1, legs);
        Assert.Empty(engineer.Queue);
        Assert.Equal(1, world.Selected[j]);
        // End B led the second leg into the diverging branch.
        Assert.Equal(2, train.EndB.Track);
        Assert.InRange(train.EndB.Offset, 395, 400.5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchbackCanFinishAnAlmostStoppedPullOnTheCommonStem(bool bLeads)
    {
        var (world, j) = Wye();
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        TrainState Orient(TrainState state)
        {
            if (bLeads)
            {
                (state.EndA, state.EndB) = (state.EndB, state.EndA);
                (state.OutwardA, state.OutwardB) = (state.OutwardB, state.OutwardA);
            }
            return state;
        }
        engineer.Tick(0.2, Orient(new NetworkTrain(world, new TrackPosition(1, 150), TrackDirection.Backward, 80).State()), world);
        var state = Orient(new NetworkTrain(world, new TrackPosition(0, 83.8), TrackDirection.Forward, 80).State());
        // 11.2 m short of the planned pull. Keep the full mark at speed.
        state.SpeedTowardA = bLeads ? -1 : 1;
        engineer.Tick(0.2, state, world);
        Assert.Equal(11.2, engineer.StopAt - engineer.Progress, 3);
        // At 0.4 km/h with the tail already 3.8 m past the points, finish stopping.
        state.SpeedTowardA *= 0.4 / 3.6;
        var braking = engineer.Tick(0.2, state, world);
        Assert.Equal(0, engineer.TargetSpeed);
        Assert.Equal(0, braking.Controls.Throttle);
        Assert.Equal(0, engineer.LegIndex);
        Assert.Empty(world.Throws);
        state.SpeedTowardA = 0;
        engineer.Tick(0.2, state, world);
        Assert.Equal(1, engineer.LegIndex);
        engineer.Tick(0.2, state, world);
        Assert.Equal(1, world.Selected[j]);
        Assert.Equal(bLeads ? ConsistEnd.A : ConsistEnd.B, engineer.ActiveLeg.Leader);
    }

    [Theory]
    [InlineData(2.4, false, false)]
    [InlineData(3.4, false, false)]
    [InlineData(3.8, true, false)]
    [InlineData(3.8, false, true)]
    public void SwitchbackKeepsPullingWhileTheMeasuredRearOrTheSwitchIsFoul(double rear, bool onPoints, bool onBranch)
    {
        var (world, j) = Wye();
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        engineer.Tick(0.2, new NetworkTrain(world, new TrackPosition(1, 150), TrackDirection.Backward, 80).State(), world);
        var state = new NetworkTrain(world, new TrackPosition(0, 83.8), TrackDirection.Forward, 80).State();
        state.EndB = new TrackPosition(0, rear);
        world.OwnCarsAcross = n => n == j && onPoints;
        if (onBranch)
            world.Occupancy.Add(1, new OccupiedSpan(18, 30, owner: 9));
        engineer.Tick(0.2, state, world);
        Assert.Equal(11.2, engineer.StopAt - engineer.Progress, 3);
        Assert.Equal(0, engineer.LegIndex);
        Assert.Empty(world.Throws);
    }

    [Fact]
    public void SwitchbackReplansIfTheFrontReachesTheMarkWithTheTailStillOnTheOldBranch()
    {
        var (world, _) = Wye();
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        engineer.Tick(0.2, new NetworkTrain(world, new TrackPosition(1, 150), TrackDirection.Backward, 80).State(), world);
        var state = new NetworkTrain(world, new TrackPosition(0, 95), TrackDirection.Forward, 80).State();
        state.EndB = new TrackPosition(1, 1);
        state.OutwardB = TrackDirection.Forward;
        var output = engineer.Tick(0.2, state, world);
        Assert.Null(engineer.Route);
        Assert.Equal(0, output.Controls.Throttle);
        Assert.Empty(world.Throws);
    }

    [Fact]
    public void AmericanSwitchbackWaitsForPipeRechargeBeforeTakingPowerAgain()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(1, 150), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 400)));
        var chargingTicks = 0;
        var charging = false;
        var resumed = false;
        Drive.Run(engineer, train, world, until: () => resumed, state: state =>
        {
            charging = engineer.LegIndex == 1 && chargingTicks < 100;
            if (charging)
                chargingTicks++;
            state.AirKnown = state.AmericanAir = state.Controls.SlowAir = true;
            state.CarPipeMin = charging ? 4.2 : 4.95;
            return state;
        }, onOutput: output =>
        {
            if (charging)
                Assert.Equal(0, output.Controls.Throttle);
            else if (chargingTicks == 100 && output.Controls.Throttle > 0)
                resumed = true;
        });
        Assert.True(resumed, engineer.Status);
    }

    [Theory]
    [InlineData(0.7, false)] // A short cut on the independent.
    [InlineData(0.15, true)] // A heavier train on air.
    public void SteamDriversSlidingOnARoadStopReleaseWithoutDroppingTrainAir(double share, bool onAir)
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 0);
        var state = train.State();
        state.SpeedTowardA = 9.2;
        state.Controls.ManualLapLocoBrake = state.Controls.SlowAir = true;
        state.LocoMassShare = share;
        state.LocoBrakeCylinderShare = 0.9;
        var initial = engineer.Tick(0.2, state, world).Controls;
        Assert.Equal(onAir, initial.TrainBrake > 0);
        state.WheelSliding = state.LocoWheelSliding = true;
        state.WheelSlideLevel = 0.85;
        var sliding = engineer.Tick(0.2, state, world).Controls;
        Assert.Equal(0, sliding.LocoBrake);
        Assert.Equal(0, sliding.Throttle);
        Assert.Equal(onAir, sliding.BailOff);
        Assert.True(sliding.TrainBrake >= initial.TrainBrake);
    }

    [Fact]
    public void ItStopsShortOfStandingCars()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 500), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.Settings.BlockedReplanAfter = 1e9;
        // Planned while the way was clear; then cars stand across it.
        engineer.GoTo(new Waypoint(new TrackPosition(1, 300)));
        engineer.Tick(0.2, train.State(), world);
        world.Occupancy.Add(0, new OccupiedSpan(100, 160, owner: 9));
        Drive.Run(engineer, train, world, maxSeconds: 300);
        Assert.NotEmpty(engineer.Queue);
        Assert.Equal(0, train.EndA.Track);
        // Stopped short of the cars' far end (160) by about the gap.
        Assert.InRange(train.EndA.Offset, 160 + engineer.Settings.CarGap - 1, 160 + engineer.Settings.CarGap + 4);
        Assert.StartsWith("Waiting", engineer.Status);
    }

    [Fact]
    public void ItPlansNoRouteThroughStandingCars()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 500), TrackDirection.Backward, 80);
        world.Occupancy.Add(0, new OccupiedSpan(100, 160, owner: 9));
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(1, 300)));
        Drive.Run(engineer, train, world, maxSeconds: 60);
        Assert.Equal("No route to the waypoint", engineer.Status);
        Assert.InRange(train.EndA.Offset, 499, 501);
        // Moving cars don't bar it: they will likely have cleared by the time it gets there.
        world.Occupancy.MarkMoving(9);
        Drive.Run(engineer, train, world, maxSeconds: 5);
        Assert.NotNull(engineer.Route);
    }

    [Fact]
    public void ItWaitsAtASwitchItCannotSet()
    {
        var (world, j) = Wye();
        world.Locked.Add(j);
        var train = new NetworkTrain(world, new TrackPosition(0, 400), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.Settings.BlockedReplanAfter = 1e9;
        // Plan while the switch is free, then lock it: it must stop short of it.
        world.Locked.Clear();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 300)));
        engineer.Tick(0.2, train.State(), world);
        world.Locked.Add(j);
        world.Selected[j] = 0;
        Drive.Run(engineer, train, world, maxSeconds: 300);
        Assert.Equal(0, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, engineer.Settings.SwitchStandoff - 1, engineer.Settings.SwitchStandoff + 4);
        Assert.Equal(0, world.Selected[j]);
    }

    [Fact]
    public void RoadModeStopsBeforeTheBufferStop()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 100), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 40 / 3.6);
        Drive.Run(engineer, train, world, maxSeconds: 400);
        Assert.Equal(0, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, 600 - engineer.Settings.BufferStandoff - 5, 600 - 0.5);
        Assert.StartsWith("Stopped", engineer.Status);
    }

    [Fact]
    public void YardModeMovesTheDistanceAsked()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetYard(ConsistEnd.B, 120);
        Drive.Run(engineer, train, world, maxSeconds: 300);
        // End B started at 220 and moved 120 m toward the switch.
        Assert.Equal(0, train.EndB.Track);
        Assert.InRange(train.EndB.Offset, 100 - 0.5, 104);
        Assert.Equal("Yard move done", engineer.Status);
    }

    [Fact]
    public void QueuedWaypointsRunInTurn()
    {
        var (world, j) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.Enqueue(new Waypoint(new TrackPosition(2, 300)));
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 400)));
        engineer.Enqueue(new Waypoint(new TrackPosition(1, 250)));
        Drive.Run(engineer, train, world, maxSeconds: 2400, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.Equal(0, world.Selected[j]);
        var end = train.EndA.Track == 1 ? train.EndA : train.EndB;
        Assert.Equal(1, end.Track);
        Assert.InRange(end.Offset, 245, 250.5);
    }

    [Fact]
    public void ItRunsInToCarsPastACoupleWaypointAndCouples()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        // Three cars standing up the diverging branch, 20 m past where the player clicked.
        world.Occupancy.Add(2, new OccupiedSpan(300, 345, owner: 9));
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 280), WaypointAction.Couple));
        var touchedAt = double.NaN;
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0, onOutput: output =>
        {
            if (output.CoupleAt != ConsistEnd.A || train.CarCount > 6)
                return;
            var gap = 300 - train.EndA.Offset;
            if (train.EndA.Track == 2 && gap <= 1.5)
            {
                touchedAt = Math.Abs(train.SpeedTowardA);
                world.Occupancy.Clear();
                train.CoupleOn(ConsistEnd.A, 45, 3);
            }
        });
        Assert.Empty(engineer.Queue);
        Assert.Equal(9, train.CarCount);
        // It came in at coupling speed, not at line speed.
        Assert.True(touchedAt <= 1.5, $"touched at {touchedAt:F2} m/s");
    }

    [Fact]
    public void ACoupleWaypointWithNoCarsStopsThere()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 280), WaypointAction.Couple) { WaitSeconds = 5 });
        string? status = null;
        Drive.Run(engineer, train, world, until: () =>
        {
            if (engineer.Status.StartsWith("No cars"))
                status = engineer.Status;
            return engineer.Queue.Count == 0;
        });
        Assert.NotNull(status);
        Assert.Equal(2, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, 275, 280.5);
    }

    [Fact]
    public void AnUncoupleWaypointAsksForTheCutOnArrival()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 300), WaypointAction.Uncouple) { CarCount = 2 });
        CutRequest? cut = null;
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0, onOutput: output =>
        {
            if (output.Cut.HasValue)
            {
                Assert.True(Math.Abs(train.SpeedTowardA) < 0.1, "cut while moving");
                cut = output.Cut;
            }
        });
        Assert.NotNull(cut);
        Assert.Equal(2, cut!.Value.Cars);
        Assert.True(cut.Value.SetHandbrakes);
    }

    [Fact]
    public void RoadAtNoSpeedStaysPut()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetRoad(ConsistEnd.A, 0);
        Drive.Run(engineer, train, world, maxSeconds: 60);
        Assert.Equal(new TrackPosition(0, 300), train.EndA);
    }

    [Fact]
    public void AnOrderGivenWhileRollingTheOtherWayStopsBeforeReversing()
    {
        var (world, _) = Wye();
        // Rolling at 6 m/s toward end B (away from the switch); the waypoint lies past the switch, end A's way.
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        train.SetSpeed(-6);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 300)));
        // The harness throws if the reverser changes while moving.
        Drive.Run(engineer, train, world, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.Equal(2, train.EndA.Track);
    }

    [Fact]
    public void AWaypointAmongStandingCarsIsReachedAlongsideThem()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Backward, 80);
        // Cars stand over the waypoint.
        world.Occupancy.Add(2, new OccupiedSpan(250, 330, owner: 9));
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(2, 300), WaypointAction.Uncouple) { CarCount = 1 });
        CutRequest? cut = null;
        Drive.Run(engineer, train, world, maxSeconds: 600, until: () => engineer.Queue.Count == 0,
            onOutput: o => cut ??= o.Cut);
        Assert.Empty(engineer.Queue);
        Assert.NotNull(cut);
        Assert.Equal(2, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, 250 - engineer.Settings.CarGap - 3, 250 - engineer.Settings.CarGap + 1);
    }

    [Fact]
    public void AYardMoveIntoABufferStopKeepsItsDistance()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 560), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.SetYard(ConsistEnd.A, 100);
        Drive.Run(engineer, train, world, maxSeconds: 200);
        Assert.InRange(train.EndA.Offset, 600 - engineer.Settings.BufferStandoff - 3, 600 - 0.5);
    }

    [Fact]
    public void ItWontPassASwitchWithCarsFoulingTheOtherBranch()
    {
        // In game (2026-11-04) a DE2 side-swiped cars standing on a switch's other
        // branch near the frog, where the two branches run a car's width apart.
        var (world, j) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Backward, 20);
        var engineer = new Engineer();
        engineer.Settings.BlockedReplanAfter = 1e9;
        engineer.GoTo(new Waypoint(new TrackPosition(1, 300)));
        // Cars set out 8-30 m up the diverging branch, across its clearance point, once the
        // train is on its way (a route isn't planned past cars already standing there).
        var set = false;
        Drive.Run(engineer, train, world, maxSeconds: 300, until: () =>
        {
            if (!set && engineer.Route != null)
            {
                set = true;
                world.Occupancy.Add(2, new OccupiedSpan(8, 30, owner: 9));
            }
            return false;
        });
        // It stopped short of the switch's points (track 0, offset 0) and waits.
        Assert.Equal(0, train.EndA.Track);
        Assert.InRange(train.EndA.Offset, engineer.Settings.CarGap - 1, engineer.Settings.CarGap + 4);
        Assert.StartsWith("Waiting", engineer.Status);
    }

    [Fact]
    public void CarsWellClearOfTheSwitchDontHoldItUp()
    {
        var (world, _) = Wye();
        var train = new NetworkTrain(world, new TrackPosition(0, 300), TrackDirection.Backward, 20);
        // Cars far up the diverging branch, beyond the fouling reach.
        world.Occupancy.Add(2, new OccupiedSpan(200, 230, owner: 9));
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(1, 300)));
        Drive.Run(engineer, train, world, maxSeconds: 400, until: () => engineer.Queue.Count == 0);
        Assert.Empty(engineer.Queue);
        Assert.Equal(1, train.EndA.Track);
    }
}
