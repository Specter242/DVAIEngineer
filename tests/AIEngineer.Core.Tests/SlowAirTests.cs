using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

/// <summary>
/// The controller on Realistic Brakes' air: slow to apply down the train,
/// American direct release, and the weak brake of loaded cars on Period
/// loading. It should stop at the mark without ever easing the train
/// brake on a moving train, and hold a downgrade by setting it.
/// </summary>
public class SlowAirTests
{
    private sealed record Run(double StopPosition, double MaxOverspeed, double Time, int EaseOffs, double LastTrainBrake, double StopAt, List<(double Position, double Speed)> Releases)
    {
        /// <summary>
        /// Easings of the brake on a moving train while braking for the stop
        /// (its last 600 m), other than the intentional let-go slow and near it
        /// (<see cref="ControlTuning.AirLetGoDistance"/> / <see cref="ControlTuning.AirLetGoFar"/>):
        /// far from a stop a release is fine, the cars recharging before they're needed.
        /// </summary>
        public int StrayEaseOffs => Releases.Count(r => StopAt - r.Position < 600
            && !(StopAt - r.Position < 41 && r.Speed < 1.6)
            && !(StopAt - r.Position < 151 && r.Speed < 3.1));
    }

    /// <summary>A DE6 and a dozen loaded cars on American equipment: 0.18 m/s² at full service, a weak loco brake on that mass.</summary>
    private static SimTrain AarFreight(double grade = 0) => new()
    {
        Mass = 900_000,
        MaxTractiveForce = 300_000,
        Power = 2_000_000,
        TrainBrakeDecel = 0.18,
        LocoBrakeDecel = 0.04,
        ApplyLag = 7,
        ReleaseLag = 15,
        DirectRelease = true,
        Grade = grade,
    };

    private static readonly ControlCapabilities SlowFreight = new() { HasTrainBrake = true, SlowAir = true };

    private static Run Drive(SimTrain train, double stopAt, double maxSpeed, Func<double, bool>? dragging = null)
    {
        var planner = new SpeedPlanner();
        var baseModel = new BrakingModel(0.12, 10);
        var controller = new SpeedController();
        const double physicsDt = 0.02;
        const double tick = 0.2;
        var output = new ControlOutput();
        var maxOver = 0.0;
        var stillFor = 0.0;
        var time = 0.0;
        for (var since = tick; time < 3600; time += physicsDt, since += physicsDt)
        {
            if (since >= tick)
            {
                since = 0;
                // As the engineer does: the planned deceleration less what a grade takes, and the target a brake delay ahead.
                var model = Engineer.SlowAirModel(baseModel, controller.AirHolding);
                var target = planner.TargetSpeed(train.Position, maxSpeed, stopAt, model);
                var ahead = planner.TargetSpeed(train.Position + Math.Max(0, train.Speed) * model.Delay, maxSpeed, stopAt, model);
                output = controller.Update(new ControlInput
                {
                    Speed = train.Speed,
                    Target = target,
                    TargetAhead = ahead,
                    HasTargetAhead = true,
                    ToStop = stopAt - train.Position,
                    Dt = tick,
                    Uphill = train.Grade,
                    BrakesDragging = dragging?.Invoke(time) ?? false,
                }, SlowFreight);
                maxOver = Math.Max(maxOver, train.Speed - maxSpeed);
            }
            train.Step(output.Throttle, Math.Max(output.TrainBrake, output.DynamicBrake * 0.6), output.LocoBrake, physicsDt);
            stillFor = Math.Abs(train.Speed) < 0.01 && train.Position > 1 ? stillFor + physicsDt : 0;
            if (stillFor > 5)
                break;
        }
        return new Run(train.Position, maxOver, time, train.EaseOffsWhileMoving, output.TrainBrake, stopAt, train.EaseOffs);
    }

    [Theory]
    [InlineData(-0.009, 37, true)]
    [InlineData(-0.013, 70, true)]
    [InlineData(-0.013, 37, false)]
    [InlineData(-0.016, 70, false)]
    [InlineData(-0.025, 37, false)]
    [InlineData(-0.009, 15, false)]
    public void SteamBailsOnAShortCutOnlyWithRoomAndAnEasingGrade(double grade, double room, bool bail)
    {
        var controller = new SpeedController();
        var caps = SlowFreight;
        caps.ContinuousThrottle = caps.ManualLapLocoBrake = true;
        var input = new ControlInput
        {
            Dt = 0.2, Speed = 3, Target = 2, ToStop = 125, Uphill = -0.016,
            ChestKnown = true, ChestPressure = 2, FeedPressure = 14, CarCount = 6,
            LocoMassShare = 0.4,
        };
        Assert.True(controller.Update(input, caps).TrainBrake > 0);
        input.CarBrakesApplied = input.BrakesDragging = true;
        input.LocoBrakeCylinderShare = 0.67;
        input.Uphill = grade;
        input.ToStop = room;
        input.Target = 1.7;
        input.Speed = 0.45;
        ControlOutput output = default;
        for (var i = 0; i < 30; i++)
        {
            input.Speed -= 0.008;
            output = controller.Update(input, caps);
        }
        Assert.Equal(bail, output.BailOff);
        Assert.True(output.TrainBrake > 0);
        if (bail) Assert.Equal(0, output.Throttle);
    }

    [Fact]
    public void DownhillCrawlBetweenStandingAndBailSpeedsCanRecover()
    {
        var controller = new SpeedController();
        var caps = SlowFreight;
        caps.ContinuousThrottle = caps.ManualLapLocoBrake = true;
        var input = new ControlInput
        {
            Dt = 0.2, Speed = 3, Target = 2, ToStop = 90, Uphill = -0.009,
            ChestKnown = true, ChestPressure = 2, FeedPressure = 14,
        };
        Assert.True(controller.Update(input, caps).TrainBrake > 0);
        input.Speed = 0.075;
        input.LocoBrakeCylinderShare = 0.67;
        input.CarBrakesApplied = input.BrakesDragging = true;
        for (var i = 0; i < 25; i++)
            controller.Update(input, caps);
        var recovery = controller.Update(input, caps);
        Assert.True(recovery.TrainBrake > 0);
        Assert.InRange(recovery.Throttle, 0.01, 0.10);
    }

    [Fact]
    public void SteamLetsGravityStartTheSwitchMoveBeforePoweringAgainstASet()
    {
        var controller = new SpeedController();
        var caps = SlowFreight;
        caps.ContinuousThrottle = true;
        var input = new ControlInput
        {
            Dt = 0.2, Speed = 0.036, Target = 3.9, ToStop = 141, Uphill = -0.016,
            LocoBrakeCylinderShare = 1, ChestKnown = true, ChestPressure = 1.1, FeedPressure = 14,
        };
        for (var i = 0; i < 20; i++)
            Assert.Equal(0, controller.Update(input, caps).Throttle);
        for (var i = 0; i < 40; i++)
        {
            input.LocoBrakeCylinderShare = 0;
            input.Speed += 0.03;
            Assert.Equal(0, controller.Update(input, caps).Throttle);
        }
        input.CarBrakesApplied = true;
        for (var i = 0; i < 30; i++)
            Assert.InRange(controller.Update(input, caps).Throttle, 0, 0.1);
        Assert.True(controller.Update(input, caps).Throttle > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteamSwitchingWaitsForAirBeforeOpeningTheRegulator(bool preferIndependent)
    {
        var controller = new SpeedController();
        var caps = SlowFreight;
        caps.ContinuousThrottle = true;
        caps.PreferIndependent = preferIndependent;
        var input = new ControlInput
        {
            Dt = 0.2, Target = 4.57, ToStop = 217, Uphill = 0.01375, BrakesDragging = true,
            CarBrakesApplied = true, ChestKnown = true, ChestPressure = 1, FeedPressure = 14.2,
            TrainMass = 63_474, GripForce = 61_784,
        };
        for (var i = 0; i < 275; i++)
        {
            var hold = controller.Update(input, caps);
            Assert.Equal(0, hold.Throttle);
            Assert.Equal(1, hold.LocoBrake);
            Assert.Equal(0, hold.TrainBrake);
        }
        input.BrakesDragging = input.CarBrakesApplied = false;
        var build = controller.Update(input, caps);
        Assert.True(build.Throttle > 0);
        Assert.Equal(1, build.LocoBrake);
        Assert.Equal(0, build.TrainBrake);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.014)]
    public void CoastsWhileCarsVentDuringASwitchingMove(double grade)
    {
        var controller = new SpeedController();
        var input = new ControlInput
        {
            Dt = 0.2, Speed = 1.5, Target = 2.5, ToStop = 70, Uphill = grade,
            BrakesDragging = true, CarBrakesApplied = true,
        };
        for (var i = 0; i < 40; i++)
            Assert.Equal(0, controller.Update(input, SlowFreight).Throttle);
        // An auxiliary reservoir still filling is distinct from a brake dragging.
        input.CarBrakesApplied = false;
        Assert.True(controller.Update(input, SlowFreight).Throttle > 0);
    }

    [Fact]
    public void ItStopsAtTheMarkEasingTheBrakeOnlyToLetItGoAtTheEnd()
    {
        var run = Drive(AarFreight(), stopAt: 2000, maxSpeed: 40 / 3.6);
        Assert.InRange(run.StopPosition, 1985, 2000.5);
        Assert.True(run.StrayEaseOffs == 0, $"released at {string.Join(", ", run.Releases.Select(r => $"{r.Position:F0} m, {r.Speed:F1} m/s"))}; stopped at {run.StopPosition:F1}");
        Assert.True(run.MaxOverspeed < 1.0, $"overspeed {run.MaxOverspeed:F2}");
    }

    [Fact]
    public void AYardMoveStopsAtTheMark()
    {
        var run = Drive(AarFreight(), stopAt: 300, maxSpeed: 12 / 3.6);
        Assert.InRange(run.StopPosition, 295, 300.5);
        Assert.Equal(0, run.StrayEaseOffs);
    }

    [Fact]
    public void ADowngradeIsHeldBySettingTheBrake()
    {
        var run = Drive(AarFreight(grade: -0.008), stopAt: 3000, maxSpeed: 30 / 3.6);
        Assert.InRange(run.StopPosition, 2980, 3000.5);
        Assert.True(run.MaxOverspeed < 2.0, $"overspeed {run.MaxOverspeed * 3.6:F1} km/h");
    }

    [Theory]
    [InlineData(-0.015, 0.24, 3.0)]
    [InlineData(-0.021, 0.26, 3.5)]
    [InlineData(-0.028, 0.30, 5.0)]
    public void SteepDowngradeAnticipatesSlowAirAndHoldsNearLimit(double grade, double trainBrakeDecel, double maxOverKmh)
    {
        var train = AarFreight(grade);
        train.TrainBrakeDecel = trainBrakeDecel;
        train.LocoBrakeDecel = 0.05;
        train.ApplyLag = 8;
        var run = Drive(train, stopAt: 2000, maxSpeed: 25 / 3.6);
        Assert.True(run.MaxOverspeed * 3.6 <= maxOverKmh,
            $"grade {grade * 100:F1}% oversped by +{run.MaxOverspeed * 3.6:F1} km/h (limit +{maxOverKmh:F1} km/h), stopped at {run.StopPosition:F1} m");
        Assert.Equal(0, run.StrayEaseOffs);
        Assert.True(run.StopPosition >= 1960 && run.StopPosition <= 2005,
            $"grade {grade * 100:F1}% stopped at {run.StopPosition:F1} m (maxOver=+{run.MaxOverspeed * 3.6:F1} km/h, lastTB={run.LastTrainBrake:F2}, releases={run.Releases.Count}, easeOffs={run.EaseOffs}, charge={train.Charge:F2}, time={run.Time:F0}s)");
    }

    [Fact]
    public void NearAStopAnOverbrakedTrainLetsTheBrakeGo()
    {
        var controller = new SpeedController();
        // Braking for a stop 300 m on: the brake goes on.
        ControlOutput output = default;
        for (var i = 0; i < 50; i++)
            output = controller.Update(new ControlInput { Speed = 8 - i * 0.05, Target = 6 - i * 0.1, ToStop = 300 - i, Dt = 0.2 }, SlowFreight);
        Assert.True(controller.AirSet > 0, "no application");
        // Then slow and under its target 30 m short: it comes off rather than stall the train there.
        output = controller.Update(new ControlInput { Speed = 1.0, Target = 1.4, ToStop = 30, Dt = 0.2 }, SlowFreight);
        Assert.Equal(0, controller.AirSet);
        Assert.Equal(0, output.TrainBrake);
    }

    [Fact]
    public void ItTakesNoPowerUntilTheBrakesAreOff()
    {
        var controller = new SpeedController();
        var output = controller.Update(new ControlInput { Speed = 0, Target = 3, ToStop = 500, Dt = 0.2, BrakesDragging = true }, SlowFreight);
        Assert.True(controller.WaitingForAir);
        Assert.Equal(0, output.Throttle);
        Assert.Equal(0, output.TrainBrake);
        Assert.Equal(1, output.LocoBrake);
        // Once they're off it starts.
        for (var i = 0; i < 20; i++)
            output = controller.Update(new ControlInput { Speed = 0, Target = 3, ToStop = 500, Dt = 0.2 }, SlowFreight);
        Assert.False(controller.WaitingForAir);
        Assert.True(output.Throttle > 0);
    }

    [Fact]
    public void AStartWaitsForTheCarsToRelease()
    {
        // The cars take 40 s to come off after the order: the train must not move before.
        var train = AarFreight();
        var run = Drive(train, stopAt: 400, maxSpeed: 12 / 3.6, dragging: t => t < 40);
        Assert.InRange(run.StopPosition, 395, 400.5);
        Assert.True(run.Time > 40);
    }

    [Fact]
    public void StockAirIsUnchanged()
    {
        // Without slow air, the stand is held on the train brake as before.
        var controller = new SpeedController();
        var held = controller.Held(new ControlCapabilities { HasTrainBrake = true });
        Assert.Equal(controller.Tuning.HoldTrainBrake, held.TrainBrake);
        // Under slow air a short stand keeps only what is set; a long one sets the hold.
        Assert.Equal(0, controller.Held(SlowFreight).TrainBrake);
        Assert.Equal(controller.Tuning.HoldTrainBrake, controller.Held(SlowFreight, firm: true).TrainBrake);
    }

    [Fact]
    public void WithCarsTheLocoBrakeStaysLightWhileMovingAndHoldsOnceStopped()
    {
        var run = DriveWatchingLoco(AarFreight(), stopAt: 2000, maxSpeed: 40 / 3.6, SlowFreight);
        Assert.InRange(run.Stop, 1985, 2000.5);
        Assert.True(run.LocoMovingOver < 3, $"loco brake over {new SpeedController().Tuning.LocoBrakeWithCars} for {run.LocoMovingOver:F1} s on the move");
        Assert.Equal(1, run.LocoAtStand);
        var stock = DriveWatchingLoco(new SimTrain(), stopAt: 2000, maxSpeed: 20, new ControlCapabilities { HasTrainBrake = true });
        Assert.InRange(stock.Stop, 1997, 2000.5);
        Assert.True(stock.LocoMovingOver < 3, $"stock: loco brake heavy for {stock.LocoMovingOver:F1} s on the move");
        Assert.Equal(1, stock.LocoAtStand);
    }

    [Fact]
    public void ALightEngineStillStopsOnTheLocoBrake()
    {
        var output = new SpeedController().Update(new ControlInput { Speed = 1, Target = 0.5, ToStop = 1.2, Dt = 0.2 }, new ControlCapabilities { HasTrainBrake = false });
        Assert.Equal(1, output.LocoBrake);
    }

    [Fact]
    public void ServiceReductionWithCarsBailsOffAndKeepsLocoBrakeZero()
    {
        var controller = new SpeedController();
        ControlOutput output = default;
        // Normal moving service application on slow air with 10 cars (LocoMassShare 0.15 <= 0.35).
        for (var i = 0; i < 10; i++)
            output = controller.Update(new ControlInput
            {
                Speed = 10.0,
                Target = 9.0,
                ToStop = 500,
                Dt = 0.2,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.True(output.TrainBrake > 0.01, "expected service train brake application");
        Assert.True(output.BailOff, "expected engine brake bail-off during moving service reduction");
        Assert.Equal(0, output.LocoBrake);

        // Stretch braking / coasting under the set application keeps BailOff true and LocoBrake at 0.
        output = controller.Update(new ControlInput
        {
            Speed = 8.8,
            Target = 9.0,
            ToStop = 300,
            Dt = 0.2,
            LocoMassShare = 0.15,
        }, SlowFreight);
        Assert.True(output.TrainBrake > 0.01);
        Assert.True(output.BailOff);
        Assert.Equal(0, output.LocoBrake);
    }

    [Fact]
    public void NoBailWhenBehindCurvePastMarkStandingHoldingShortCutOrStockAir()
    {
        // Behind the braking curve (> BailBehindCurve = 3.5 m/s over target): no bail, engine brake helps.
        var behind = new SpeedController();
        var outBehind = behind.Update(new ControlInput
        {
            Speed = 13.0,
            Target = 9.0,
            ToStop = 300,
            Dt = 0.2,
            LocoMassShare = 0.15,
        }, SlowFreight);
        Assert.True(outBehind.TrainBrake > 0.01);
        Assert.False(outBehind.BailOff);
        Assert.True(outBehind.LocoBrake > behind.Tuning.LocoBrakeWithCars);

        // Normal slow-air braking lag (2.0 m/s over target <= BailBehindCurve, not gaining): still bails.
        var normalLag = new SpeedController();
        normalLag.Update(new ControlInput { Speed = 11.2, Target = 9.0, ToStop = 300, Dt = 0.2, LocoMassShare = 0.15 }, SlowFreight);
        var outLag = normalLag.Update(new ControlInput
        {
            Speed = 11.0,
            Target = 9.0,
            ToStop = 300,
            Dt = 0.2,
            LocoMassShare = 0.15,
        }, SlowFreight);
        Assert.True(outLag.TrainBrake > 0.01);
        Assert.True(outLag.BailOff);
        Assert.Equal(0, outLag.LocoBrake);

        // Steep downgrade runaway: over target by > 1 m/s and STILL accelerating on a downgrade -> suppress bail and apply engine brake.
        var downhill = new SpeedController();
        ControlOutput outDown = default;
        for (var i = 0; i < 6; i++)
            outDown = downhill.Update(new ControlInput
            {
                Speed = 8.0 + i * 0.05,
                Target = 6.9,
                ToStop = 500,
                Dt = 0.2,
                Uphill = -0.015,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.True(outDown.TrainBrake > 0.01);
        Assert.False(outDown.BailOff);
        Assert.True(outDown.LocoBrake > downhill.Tuning.LocoBrakeWithCars);
        // Once suppressed on that downgrade application, dipping back under BailBehindCurve must not dump the engine brake before the stop.
        var outDownAfter = downhill.Update(new ControlInput
        {
            Speed = 7.8,
            Target = 6.9,
            ToStop = 200,
            Dt = 0.2,
            Uphill = -0.015,
            LocoMassShare = 0.15,
        }, SlowFreight);
        Assert.True(outDownAfter.TrainBrake > 0.01);
        Assert.False(outDownAfter.BailOff);

        // On level track (Uphill == 0), brief positive acceleration (e.g. steam-chest lag) must NOT latch bail off.
        var levelLag = new SpeedController();
        ControlOutput outLevel = default;
        for (var i = 0; i < 6; i++)
            outLevel = levelLag.Update(new ControlInput
            {
                Speed = 8.0 + i * 0.05,
                Target = 6.9,
                ToStop = 500,
                Dt = 0.2,
                Uphill = 0,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.True(outLevel.TrainBrake > 0.01);
        Assert.True(outLevel.BailOff);
        Assert.Equal(0, outLevel.LocoBrake);

        // Past the mark (ToStop <= 0): no bail.
        var past = new SpeedController();
        past.Update(new ControlInput { Speed = 8.0, Target = 7.0, ToStop = 50, Dt = 0.2, LocoMassShare = 0.15 }, SlowFreight);
        var outPast = past.Update(new ControlInput { Speed = 3.0, Target = 0, ToStop = -1.0, Dt = 0.2, LocoMassShare = 0.15 }, SlowFreight);
        Assert.False(outPast.BailOff);

        // Holding / standing: no bail and full independent holds the train.
        var holding = new SpeedController();
        holding.Update(new ControlInput { Speed = 8.0, Target = 7.0, ToStop = 50, Dt = 0.2, LocoMassShare = 0.15 }, SlowFreight);
        var outHold = holding.Update(new ControlInput { Speed = 0.05, Target = 0, ToStop = 1.0, Hold = true, Dt = 0.2, LocoMassShare = 0.15 }, SlowFreight);
        Assert.False(outHold.BailOff);
        Assert.Equal(1, outHold.LocoBrake);

        // Short heavy cut (LocoMassShare > BailMaxLocoMassShare = 0.35): engine share is needed, no bail.
        var shortCut = new SpeedController();
        var outShort = shortCut.Update(new ControlInput
        {
            Speed = 10.0,
            Target = 9.0,
            ToStop = 500,
            Dt = 0.2,
            LocoMassShare = 0.45,
        }, SlowFreight);
        Assert.True(outShort.TrainBrake > 0.01);
        Assert.False(outShort.BailOff);

        // Stock air (SlowAir = false): no bail.
        var stock = new SpeedController();
        var outStock = stock.Update(new ControlInput
        {
            Speed = 10.0,
            Target = 9.0,
            ToStop = 500,
            Dt = 0.2,
            LocoMassShare = 0.15,
        }, new ControlCapabilities { HasTrainBrake = true, SlowAir = false });
        Assert.False(outStock.BailOff);
    }

    [Fact]
    public void LightEngineWithBackupAirUsesIndependentAloneOnNormalStopAndGradeHold()
    {
        var lightCaps = new ControlCapabilities { HasTrainBrake = false, HasBackupTrainBrake = true };
        var train = new SimTrain
        {
            Mass = 120_000,
            MaxTractiveForce = 180_000,
            Power = 1_200_000,
            TrainBrakeDecel = 0.8,
            LocoBrakeDecel = 0.7,
        };
        var planner = new SpeedPlanner();
        var model = new BrakingModel(0.25, 3);
        var controller = new SpeedController();
        var output = new ControlOutput();
        var peakAuto = 0.0;
        var stillFor = 0.0;
        for (double time = 0, since = 0.2; time < 300; time += 0.02, since += 0.02)
        {
            if (since >= 0.2)
            {
                since = 0;
                var target = planner.TargetSpeed(train.Position, 12.0, 350.0, model);
                output = controller.Update(new ControlInput
                {
                    Speed = train.Speed,
                    Target = target,
                    ToStop = 350.0 - train.Position,
                    Dt = 0.2,
                    LocoMassShare = 1.0,
                    LocoBrakeCylinderShare = output.LocoBrake,
                }, lightCaps);
                peakAuto = Math.Max(peakAuto, output.TrainBrake);
            }
            train.Step(output.Throttle, output.TrainBrake, output.LocoBrake, 0.02);
            stillFor = Math.Abs(train.Speed) < 0.01 && train.Position > 1 ? stillFor + 0.02 : 0;
            if (stillFor > 3)
                break;
        }
        Assert.InRange(train.Position, 345, 352);
        Assert.Equal(0, peakAuto);

        // Holding on a 1.5% grade stays on independent alone while stationary.
        var held = controller.Held(lightCaps, speed: 0.0, grade: 0.015);
        Assert.Equal(0, held.TrainBrake);
        Assert.Equal(1, held.LocoBrake);
    }

    [Fact]
    public void LightEngineWithManualLapIndependentWaitsForCylinderBeforeBackupAir()
    {
        var s6Light = new ControlCapabilities
        {
            HasTrainBrake = false,
            HasBackupTrainBrake = true,
            ManualLapLocoBrake = true,
        };
        var controller = new SpeedController();
        ControlOutput output = default;
        // S-6 independent cylinder still building (< 0.85) over 5 seconds while overspeeding: no premature automatic dump.
        for (var i = 0; i < 25; i++)
        {
            output = controller.Update(new ControlInput
            {
                Speed = 8.0,
                Target = 4.0,
                ToStop = 80 - i * 1.5,
                Dt = 0.2,
                LocoMassShare = 1.0,
                LocoBrakeCylinderShare = 0.45,
            }, s6Light);
        }
        Assert.Equal(0, output.TrainBrake);
        Assert.True(output.LocoBrake >= 0.99);

        // Once cylinder IS full (>= 0.85) and the engine still fails to slow for >= IndependentBackupWait (3 s), backup air engages.
        for (var i = 0; i < 20; i++)
        {
            output = controller.Update(new ControlInput
            {
                Speed = 8.0,
                Target = 4.0,
                ToStop = 60,
                Dt = 0.2,
                LocoMassShare = 1.0,
                LocoBrakeCylinderShare = 0.92,
            }, s6Light);
        }
        Assert.True(output.TrainBrake > 0.01, "expected backup automatic brake after full independent failed to decelerate");

        // Far past the mark while still moving fast: immediate emergency backup automatic brake.
        var past = new SpeedController();
        var outPast = past.Update(new ControlInput
        {
            Speed = 2.5,
            Target = 0,
            ToStop = -6.0,
            Dt = 0.2,
            LocoMassShare = 1.0,
            LocoBrakeCylinderShare = 0.4,
        }, s6Light);
        Assert.Equal(1, outPast.TrainBrake);
    }

    [Theory]
    [InlineData(5, 4.0, 0.25)]
    [InlineData(10, 7.0, 0.14)]
    [InlineData(20, 12.0, 0.08)]
    public void StopsCleanlyAcrossConsistLengthsWithBailAndGraduatedSpot(int carCount, double applyLag, double locoMassShare)
    {
        Assert.True(SpeedController.AirBuildWait(5) < SpeedController.AirBuildWait(10));
        Assert.True(SpeedController.AirBuildWait(10) < SpeedController.AirBuildWait(20));

        var train = new SimTrain
        {
            Mass = 120_000 + carCount * 75_000,
            MaxTractiveForce = 300_000,
            Power = 2_000_000,
            TrainBrakeDecel = 0.18,
            LocoBrakeDecel = 0.35 * locoMassShare,
            ApplyLag = applyLag,
            ReleaseLag = applyLag * 2,
            DirectRelease = true,
        };
        var planner = new SpeedPlanner();
        var baseModel = new BrakingModel(0.12, Math.Max(8, applyLag + 3));
        var controller = new SpeedController();
        const double stopAt = 1500;
        const double maxSpeed = 40 / 3.6;
        var output = new ControlOutput();
        var serviceTicks = 0;
        var bailedTicks = 0;
        var peakLocoIn20m = 0.0;
        var stillFor = 0.0;

        for (double time = 0, since = 0.2; time < 1800; time += 0.02, since += 0.02)
        {
            if (since >= 0.2)
            {
                since = 0;
                var model = Engineer.SlowAirModel(baseModel, controller.AirHolding);
                var target = planner.TargetSpeed(train.Position, maxSpeed, stopAt, model);
                var ahead = planner.TargetSpeed(train.Position + Math.Max(0, train.Speed) * model.Delay, maxSpeed, stopAt, model);
                var toStop = stopAt - train.Position;
                output = controller.Update(new ControlInput
                {
                    Speed = train.Speed,
                    Target = target,
                    TargetAhead = ahead,
                    HasTargetAhead = true,
                    ToStop = toStop,
                    Dt = 0.2,
                    LocoMassShare = locoMassShare,
                    CarCount = carCount,
                }, SlowFreight);
                if (train.Speed > 2.0 && toStop > 20.0 && output.TrainBrake > 0.01)
                {
                    serviceTicks++;
                    if (output.BailOff && output.LocoBrake == 0)
                        bailedTicks++;
                }
                if (train.Speed > 0.5 && toStop > 0.0 && toStop <= 20.0)
                    peakLocoIn20m = Math.Max(peakLocoIn20m, output.LocoBrake);
            }
            train.Step(output.Throttle, output.TrainBrake, output.LocoBrake, 0.02);
            stillFor = Math.Abs(train.Speed) < 0.01 && train.Position > 1 ? stillFor + 0.02 : 0;
            if (stillFor > 3)
                break;
        }

        var overshoot = train.Position - stopAt;
        Assert.InRange(overshoot, -15.0, 3.0);
        Assert.True(serviceTicks >= 20, $"{carCount} cars: expected sustained service braking, got {serviceTicks} ticks");
        Assert.True(bailedTicks * 10 >= serviceTicks * 9, $"{carCount} cars: only {bailedTicks}/{serviceTicks} ticks bailed");
        Assert.True(peakLocoIn20m <= 0.70, $"{carCount} cars: loco brake slammed to {peakLocoIn20m:F2} inside 20 m");
    }

    [Fact]
    public void HeldDescentUnlatchesBailOnceCarsCatchGrade()
    {
        var controller = new SpeedController();
        ControlOutput output = default;
        // Steep downgrade overspeed while still accelerating: suppresses bail and latches off.
        for (var i = 0; i < 6; i++)
            output = controller.Update(new ControlInput
            {
                Speed = 8.0 + i * 0.05,
                Target = 6.9,
                ToStop = 600,
                Dt = 0.2,
                Uphill = -0.015,
                LocoMassShare = 0.15,
                CarCount = 12,
            }, SlowFreight);
        Assert.False(output.BailOff);

        // Once the cars' brakes catch the grade well away from the stop (ToStop > 300 m) and hold/slow
        // the train under target + 1 m/s for >= 5 s, bail unlatches so engine tires don't overheat.
        for (var i = 0; i < 35; i++)
            output = controller.Update(new ControlInput
            {
                Speed = Math.Max(6.8, 7.6 - i * 0.02),
                Target = 6.9,
                ToStop = 500 - i * 1.4,
                Dt = 0.2,
                Uphill = -0.015,
                LocoMassShare = 0.15,
                CarCount = 12,
            }, SlowFreight);
        Assert.True(output.TrainBrake > 0.01);
        Assert.True(output.BailOff, "expected bail-off to resume once the cars hold the descent");
        Assert.Equal(0, output.LocoBrake);
    }

    [Fact]
    public void DownhillDepartureWaitsForAuxiliaryReservoirsAndKeepsHandbrakesWhileCharging()
    {
        var engineer = new Engineer();
        var state = new TrainState
        {
            OnTrack = true,
            CanMove = true,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 4.6,
            CarAuxMin = 4.0,
            CarCylinderMax = 0.0,
            HandbrakesOn = 0,
            RiseTowardA = -0.025,
            Controls = SlowFreight,
        };
        // Level: 4.0 bar aux >= 3.5 bar is ready; downhill: 4.0 bar < 4.6 bar must wait.
        Assert.True(engineer.AirReady(state, downhill: false));
        Assert.False(engineer.AirReady(state, downhill: true));

        state.CarAuxMin = 4.65;
        Assert.True(engineer.AirReady(state, downhill: true));

        // Unknown aux (stock air or vacuum): AirReady relies on pipe + cylinder only.
        state.AuxKnown = false;
        state.CarAuxMin = 0;
        Assert.True(engineer.AirReady(state, downhill: true));
    }

    [Fact]
    public void HeavyServiceNearStopDoesNotReleaseAtThreeMetersPerSecondAndUnlatchesBailBelowTarget()
    {
        var controller = new SpeedController();
        ControlOutput output = default;
        // Build up to full service on a steep downgrade with bail latched off.
        for (var i = 0; i < 40; i++)
            output = controller.Update(new ControlInput
            {
                Speed = 8.2 + i * 0.02,
                Target = 6.9,
                ToStop = 500 - i * 2,
                Dt = 0.2,
                Uphill = -0.025,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.True(controller.AirSet >= 0.80, $"expected heavy air set, got {controller.AirSet:F2}");
        Assert.False(output.BailOff);

        // Once the train slows below target while still decelerating (> 20 m out), bail unlatches so
        // the engine doesn't drag locked cylinder pressure while stretch-braking.
        for (var i = 0; i < 10; i++)
            output = controller.Update(new ControlInput
            {
                Speed = 3.6 - i * 0.08,
                Target = 4.2,
                ToStop = 115 - i,
                Dt = 0.2,
                Uphill = 0,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.True(output.BailOff, "expected bail-off to resume once decelerating below target");
        Assert.True(controller.AirSet >= 0.80, "heavy service must not release at 2.9 m/s inside AirLetGoFar");
    }

    [Fact]
    public void DepartureWaitLatchReappliesOnRollAndNeverTakesPowerWithHandbrakes()
    {
        var controller = new SpeedController();
        // Enter departure wait at standstill while charging.
        var outStand = controller.Update(new ControlInput
        {
            Speed = 0,
            Target = 5,
            ToStop = 400,
            Dt = 0.2,
            Uphill = -0.015,
            BrakesDragging = true,
            HandbrakesOn = true,
        }, SlowFreight);
        Assert.True(controller.WaitingForAir);
        Assert.True(controller.DepartureWaiting);
        Assert.Equal(0, outStand.Throttle);
        Assert.Equal(0, outStand.TrainBrake);
        Assert.Equal(1, outStand.LocoBrake);

        // Minor static creep (0.12 m/s < 0.25 m/s reapply threshold): does NOT chatter/vent the
        // pipe, stays in departure wait with LocoBrake=1 and Throttle=0 so the pipe can charge.
        var outCreep = controller.Update(new ControlInput
        {
            Speed = 0.12,
            Target = 5,
            ToStop = 399,
            Dt = 0.2,
            Uphill = -0.015,
            BrakesDragging = true,
            HandbrakesOn = true,
        }, SlowFreight);
        Assert.True(controller.WaitingForAir);
        Assert.False(controller.RollingDuringAirWait);
        Assert.Equal(0, outCreep.Throttle);
        Assert.Equal(0, outCreep.TrainBrake);
        Assert.Equal(1, outCreep.LocoBrake);

        // Genuine roll (>= 0.25 m/s) while still waiting: reapplies full brakes immediately,
        // and hysteresis keeps them applied at 0.10 m/s until stopped (< 0.05 m/s).
        var outRoll = controller.Update(new ControlInput
        {
            Speed = 0.30,
            Target = 5,
            ToStop = 398,
            Dt = 0.2,
            Uphill = -0.015,
            BrakesDragging = true,
            HandbrakesOn = true,
        }, SlowFreight);
        Assert.True(controller.WaitingForAir);
        Assert.True(controller.RollingDuringAirWait);
        Assert.Equal(0, outRoll.Throttle);
        Assert.Equal(1, outRoll.TrainBrake);
        Assert.Equal(1, outRoll.LocoBrake);

        var outHyst = controller.Update(new ControlInput
        {
            Speed = 0.10,
            Target = 5,
            ToStop = 397.8,
            Dt = 0.2,
            Uphill = -0.015,
            BrakesDragging = true,
            HandbrakesOn = true,
        }, SlowFreight);
        Assert.True(controller.RollingDuringAirWait);
        Assert.Equal(1, outHyst.TrainBrake);
        Assert.Equal(1, outHyst.LocoBrake);

        // Empty brake pipe (< 1.5 bar) with every hand brake already set: never vents the pipe,
        // never takes power, keeps LocoBrake=1 so the pipe can charge.
        var emptyPipeCtrl = new SpeedController();
        var outEmpty = emptyPipeCtrl.Update(new ControlInput
        {
            Speed = 0.30,
            Target = 6,
            ToStop = 300,
            Dt = 0.2,
            Uphill = -0.03,
            BrakesDragging = true,
            HandbrakesOn = true,
            PipeEmptyForBrake = true,
        }, SlowFreight);
        Assert.True(emptyPipeCtrl.WaitingForAir);
        Assert.False(emptyPipeCtrl.RollingDuringAirWait);
        Assert.Equal(0, outEmpty.Throttle);
        Assert.Equal(0, outEmpty.TrainBrake);
        Assert.Equal(1, outEmpty.LocoBrake);

        // Fresh controller at spawn creeping at 0.11 m/s with hand brakes on:
        // must never take power or drop independent brake.
        var spawnCtrl = new SpeedController();
        var outSpawn = spawnCtrl.Update(new ControlInput
        {
            Speed = 0.11,
            Target = 6,
            ToStop = 300,
            Dt = 0.2,
            Uphill = -0.03,
            BrakesDragging = true,
            HandbrakesOn = true,
        }, SlowFreight);
        Assert.True(spawnCtrl.WaitingForAir);
        Assert.Equal(0, outSpawn.Throttle);
        Assert.Equal(1, outSpawn.LocoBrake);
    }

    [Theory]
    [InlineData(0.5, 20, 450000, -0.03, true)]
    [InlineData(5.0, 20, 450000, -0.03, true)]
    [InlineData(5.0, 0, 450000, -0.03, true)]
    [InlineData(0.5, 20, 550000, -0.03, false)]
    [InlineData(5.0, 20, 0, -0.03, false)]
    [InlineData(5.0, 20, 450000, 0.03, false)]
    public void DescentCapacityIsIndependentOfCharge(double pressure, int secured, double capacity, double grade, bool refuse)
    {
        var builder = new TrackGraphBuilder();
        builder.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(builder.Build());
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(0, 700)));
        var state = new TrainState
        {
            EndA = new TrackPosition(0, 300), OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(0, 20), OutwardB = TrackDirection.Backward,
            Length = 280, CarCount = 22, PowerCars = 2, HandbrakeCars = 20,
            LocoMassShare = 0.095, LocoFront = ConsistEnd.A, LocoEnd = ConsistEnd.A,
            OnTrack = true, CanMove = true, AirKnown = true, AuxKnown = true,
            CarPipeMin = pressure, CarAuxMin = pressure, HandbrakesOn = secured,
            RiseTowardA = grade, Controls = SlowFreight, GradePull = 520000, FullBrakeResistance = capacity,
        };
        var output = engineer.Tick(0.2, state, world);
        Assert.Equal(refuse, engineer.TakeGiveUp(out var cause, out _, out _));
        if (!refuse) return;
        Assert.Equal(CantMove.InsufficientBrakes, cause);
        Assert.Equal(0, output.Controls.Throttle);
        Assert.Equal(1, output.Controls.LocoBrake);
        Assert.Equal(1, output.Controls.TrainBrake);
        Assert.False(output.ReleaseHandbrakes);
        Assert.Equal(20 - secured, output.SetHandbrakes);
        Assert.Empty(engineer.Queue);
    }

    [Fact]
    public void CreepingPast15mWithAllHandbrakesSetRefusesAndHolds()
    {
        var builder = new TrackGraphBuilder();
        builder.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(builder.Build());
        var engineer = new Engineer();
        engineer.SetWaypoints();
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 700)));

        var state = new TrainState
        {
            EndA = new TrackPosition(0, 300),
            OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(0, 20),
            OutwardB = TrackDirection.Backward,
            Length = 280,
            SpeedTowardA = 0.15,
            CarCount = 22,
            PowerCars = 2,
            HandbrakeCars = 20,
            LocoMassShare = 0.095,
            LocoFront = ConsistEnd.A,
            LocoEnd = ConsistEnd.A,
            OnTrack = true,
            CanMove = true,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 0.5,
            CarAuxMin = 0.5,
            HandbrakesOn = 20,
            RiseTowardA = -0.03,
            Controls = SlowFreight,
        };

        // Creep at 0.15 m/s for 105 s = 15.75 m (> 15 m cap): must refuse and hold on full brakes.
        EngineerOutput last = default;
        var refused = false;
        CantMove cause = CantMove.No;
        for (var i = 0; i < 110; i++)
        {
            state.EndA = new TrackPosition(0, 300 + i * 0.15);
            state.EndB = new TrackPosition(0, 20 + i * 0.15);
            last = engineer.Tick(1.0, state, world);
            if (engineer.TakeGiveUp(out cause, out _, out _))
            {
                refused = true;
                break;
            }
        }
        Assert.True(refused, "expected refusal after creeping 15 m with all hand brakes set");
        Assert.Equal(CantMove.HoldCharge, cause);
        Assert.Empty(engineer.Queue);
        Assert.Equal("Can't hold the train to charge here", engineer.Status);
        Assert.Equal(1, last.Controls.TrainBrake);
        Assert.Equal(1, last.Controls.LocoBrake);
        Assert.Equal(0, last.Controls.Throttle);
    }

    [Fact]
    public void MovingServiceStopStretchBrakeAndCouplingUnchangedWhenBrakesDragging()
    {
        // Moving normal service braking with car cylinders > 0.35 bar (BrakesDragging=true, HandbrakesOn=false)
        // must NOT trigger the departure-wait latch or slam full service.
        var controller = new SpeedController();
        ControlOutput output = default;
        for (var i = 0; i < 5; i++)
            output = controller.Update(new ControlInput
            {
                Speed = 8.0,
                Target = 7.0,
                ToStop = 400,
                Dt = 0.2,
                BrakesDragging = true,
                HandbrakesOn = false,
                LocoMassShare = 0.15,
            }, SlowFreight);
        Assert.False(controller.WaitingForAir);
        Assert.False(controller.DepartureWaiting);
        Assert.True(output.TrainBrake > 0 && output.TrainBrake < 0.8, $"expected normal first service set, got {output.TrainBrake:F2}");
        Assert.True(output.BailOff);

        // Stretch-braked run under power while cylinders are applied stays normal.
        output = controller.Update(new ControlInput
        {
            Speed = 6.5,
            Target = 7.0,
            ToStop = 350,
            Dt = 0.2,
            BrakesDragging = true,
            HandbrakesOn = false,
            LocoMassShare = 0.15,
        }, SlowFreight);
        Assert.False(controller.WaitingForAir);
        Assert.True(output.Throttle > 0);
        Assert.True(output.TrainBrake > 0 && output.TrainBrake < 0.8);

        // Coupling run-in at 0.8 m/s with car cylinders dragging (no hand brakes) stays normal.
        var coupling = new SpeedController();
        var outCouple = coupling.Update(new ControlInput
        {
            Speed = 0.8,
            Target = 0.8,
            ToStop = double.PositiveInfinity,
            Tight = true,
            Dt = 0.2,
            BrakesDragging = true,
            HandbrakesOn = false,
        }, SlowFreight);
        Assert.False(coupling.WaitingForAir);
        Assert.Equal(0, outCouple.TrainBrake);
    }

    [Fact]
    public void NeededHoldHandbrakesRespectsGradeMassAndChargedUphillStart()
    {
        var engineer = new Engineer();
        var baseTrain = new TrainState
        {
            CarCount = 12,
            PowerCars = 2,
            HandbrakeCars = 10,
            LocoMassShare = 0.17,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 4.5,
            CarAuxMin = 3.8,
            Controls = SlowFreight,
        };
        // Level or light grade: 0 hand brakes.
        var level = baseTrain; level.RiseTowardA = -0.002;
        Assert.Equal(0, engineer.NeededHoldHandbrakes(level, -0.002, downhill: false));

        // A charged uphill start with released cylinders can take power immediately.
        var uphill = baseTrain; uphill.RiseTowardA = 0.02;
        Assert.Equal(0, engineer.NeededHoldHandbrakes(uphill, 0.02, downhill: false));

        // Train independent holds with margin (short cut, LocoMassShare = 0.65 on -1.0%): 0 hand brakes.
        var shortCut = baseTrain;
        shortCut.CarCount = 3; shortCut.HandbrakeCars = 1; shortCut.LocoMassShare = 0.65; shortCut.RiseTowardA = -0.01;
        Assert.Equal(0, engineer.NeededHoldHandbrakes(shortCut, -0.01, downhill: true));

        // Already charged downhill: 0 hand brakes.
        var charged = baseTrain; charged.RiseTowardA = -0.02; charged.CarAuxMin = 4.7;
        Assert.Equal(0, engineer.NeededHoldHandbrakes(charged, -0.02, downhill: true));

        // Heavy 10-car train charging on -0.8% and -2.5%: sets proportional hand brakes.
        var mid = baseTrain; mid.RiseTowardA = -0.008;
        var hbMid = engineer.NeededHoldHandbrakes(mid, -0.008, downhill: true);
        Assert.InRange(hbMid, 3, 7);

        var steep = baseTrain; steep.RiseTowardA = -0.025;
        Assert.Equal(10, engineer.NeededHoldHandbrakes(steep, -0.025, downhill: true));
    }

    [Theory]
    [InlineData(9.2, true)]
    [InlineData(-9.2, true)]
    [InlineData(9.2, false)]
    public void MovingHoldFreesSlidingSteamDriversAndReappliesGradually(double speed, bool cars)
    {
        var world = new FakeWorld(new TrackGraphBuilder().Build());
        var engineer = new Engineer();
        engineer.SetWaypoints();
        var state = new TrainState
        {
            OnTrack = true, CanMove = true, SpeedTowardA = speed,
            Controls = new ControlCapabilities { ManualLapLocoBrake = true, HasTrainBrake = cars, SlowAir = cars },
            WheelSliding = true, WheelSlideLevel = 0.8, LocoBrakeCylinderShare = 0.75,
        };
        // A wagon sliding by itself must not release the engine.
        var held = engineer.Tick(0.2, state, world).Controls;
        Assert.Equal(1, held.LocoBrake);
        Assert.False(held.BailOff);
        state.LocoWheelSliding = true;
        for (var i = 0; i < 5; i++)
        {
            var sliding = engineer.Tick(0.2, state, world).Controls;
            Assert.Equal(0, sliding.LocoBrake);
            Assert.Equal(cars, sliding.BailOff);
            Assert.Equal(held.TrainBrake, sliding.TrainBrake);
            Assert.True(sliding.Sand);
        }
        state.WheelSliding = state.LocoWheelSliding = false;
        var recovering = engineer.Tick(0.2, state, world).Controls;
        Assert.InRange(recovering.LocoBrake, 0.01, 0.74);
        Assert.True(engineer.Tick(0.2, state, world).Controls.LocoBrake > recovering.LocoBrake);
        state.SpeedTowardA = 0;
        state.LocoWheelSliding = true;
        var stopped = engineer.Tick(0.2, state, world).Controls;
        Assert.Equal(1, stopped.LocoBrake);
        Assert.False(stopped.BailOff);
    }

    [Fact]
    public void AmericanRestartWaitsForTheLowestPipeEvenWithReleasedCylinders()
    {
        var engineer = new Engineer();
        var state = new TrainState
        {
            AirKnown = true, AmericanAir = true, Controls = SlowFreight,
            CarCount = 4, CarPipeMin = 4.2, CarCylinderMax = 0.1,
            AuxKnown = true, CarAuxMin = 4.65,
        };
        Assert.True(engineer.NeedCharge(state));
        Assert.False(engineer.AirReady(state));
        state.CarPipeMin = 4.85;
        Assert.False(engineer.AirReady(state, downhill: true));
        state.CarPipeMin = 4.9;
        Assert.True(engineer.AirReady(state, downhill: true));
        state.CarPipeMin = 4.2;
        state.AmericanAir = false;
        Assert.True(engineer.AirReady(state));
    }

    [Theory]
    [InlineData(-0.03, 10)]
    [InlineData(-0.01, 0)]
    public void CreepingAtTheMarkSecuresOnlySteepCutsBeforeRecharging(double grade, int handbrakes)
    {
        var builder = new TrackGraphBuilder();
        builder.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(builder.Build());
        var engineer = new Engineer();
        engineer.SetWaypoints();
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 700)) { Label = "mark 2" });

        var state = new TrainState
        {
            EndA = new TrackPosition(0, 300),
            OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(0, 140),
            OutwardB = TrackDirection.Backward,
            Length = 160,
            SpeedTowardA = 3,
            CarCount = 12,
            PowerCars = 2,
            HandbrakeCars = 10,
            LocoMassShare = 0.17,
            LocoFront = ConsistEnd.A,
            LocoEnd = ConsistEnd.A,
            OnTrack = true,
            CanMove = true,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 4.5,
            CarAuxMin = 3.8,
            CarCylinderMax = 2.5,
            HandbrakesOn = 0,
            RiseTowardA = grade,
            Controls = SlowFreight,
        };

        var moving = engineer.Tick(0.2, state, world);
        Assert.Equal(0, moving.SetHandbrakes);
        state.EndA = new TrackPosition(0, 699);
        state.EndB = new TrackPosition(0, 539);
        state.SpeedTowardA = 0.08;
        var held = engineer.Tick(0.2, state, world);
        Assert.Equal(handbrakes, held.SetHandbrakes);
        Assert.False(held.ReleaseHandbrakes);
        Assert.Equal(1, held.Controls.TrainBrake);
        Assert.Equal(0, held.Controls.Throttle);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.08)]
    public void MidGradeRestartSetsHandbrakesBeforeReleasingAirAndReleasesOnceCharged(double residualSpeed)
    {
        var builder = new TrackGraphBuilder();
        builder.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(builder.Build());
        var engineer = new Engineer();
        engineer.SetWaypoints();
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 700)) { Label = "mark 2" });

        var state = new TrainState
        {
            EndA = new TrackPosition(0, 300),
            OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(0, 140),
            OutwardB = TrackDirection.Backward,
            Length = 160,
            SpeedTowardA = residualSpeed,
            CarCount = 12,
            PowerCars = 2,
            HandbrakeCars = 10,
            LocoMassShare = 0.17,
            LocoFront = ConsistEnd.A,
            LocoEnd = ConsistEnd.A,
            OnTrack = true,
            CanMove = true,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 4.5,
            CarAuxMin = 3.8,
            CarCylinderMax = 2.5,
            HandbrakesOn = 0,
            RiseTowardA = -0.015,
            Controls = SlowFreight,
        };

        // Tick 1: train brake MUST stay applied while requesting hand brakes; status reports setting them.
        var out1 = engineer.Tick(0.2, state, world);
        Assert.True(out1.SetHandbrakes > 0, "expected hand brakes requested before releasing air");
        Assert.False(out1.ReleaseHandbrakes);
        Assert.True(out1.Controls.TrainBrake > 0, "train brake must stay applied until hand brakes are set");
        Assert.Equal(1, out1.Controls.LocoBrake);
        Assert.Contains("hand brake", engineer.Status);
        Assert.Contains("charge", engineer.Status);

        // Tick 2: hand brakes now set -> train brake releases to charge while hand brakes stay on.
        state.SpeedTowardA = 0;
        state.HandbrakesOn = out1.SetHandbrakes;
        var out2 = engineer.Tick(0.2, state, world);
        Assert.Equal(0, out2.SetHandbrakes);
        Assert.False(out2.ReleaseHandbrakes);
        Assert.Equal(0, out2.Controls.TrainBrake);
        Assert.Equal(1, out2.Controls.LocoBrake);
        Assert.StartsWith("Charging the reservoirs", engineer.Status);

        // Tick 3: reservoirs reach 4.6 bar, cylinders still 0.8 bar -> hand brakes stay on until cylinders release.
        state.CarAuxMin = 4.65;
        state.CarCylinderMax = 0.8;
        var out3 = engineer.Tick(0.2, state, world);
        Assert.False(out3.ReleaseHandbrakes);

        // Tick 4: cylinders released (< 0.35 bar) -> hand brakes come off with independent still full on.
        state.CarCylinderMax = 0.1;
        var out4 = engineer.Tick(0.2, state, world);
        Assert.True(out4.ReleaseHandbrakes);
        Assert.Equal(1, out4.Controls.LocoBrake);
        Assert.Equal(0, out4.Controls.Throttle);
    }

    [Fact]
    public void AirChargeStallWarnsAt90sAndRearmsWhenProgressResumesWhileLongChargeDoesNotFalseWarn()
    {
        var builder = new TrackGraphBuilder();
        builder.AddTrack(1000, new MapPoint(0, 0), new MapPoint(1000, 0));
        var world = new FakeWorld(builder.Build());
        var engineer = new Engineer();
        Assert.Equal(600, engineer.Settings.AirWaitWarning);
        engineer.SetWaypoints();
        engineer.Enqueue(new Waypoint(new TrackPosition(0, 700)));

        var state = new TrainState
        {
            EndA = new TrackPosition(0, 300),
            OutwardA = TrackDirection.Forward,
            EndB = new TrackPosition(0, 140),
            OutwardB = TrackDirection.Backward,
            Length = 160,
            CarCount = 22,
            PowerCars = 2,
            HandbrakeCars = 20,
            LocoMassShare = 0.095,
            LocoFront = ConsistEnd.A,
            LocoEnd = ConsistEnd.A,
            OnTrack = true,
            CanMove = true,
            AirKnown = true,
            AuxKnown = true,
            CarPipeMin = 1.0,
            CarAuxMin = 0.5,
            HandbrakesOn = 20,
            RiseTowardA = -0.025,
            Controls = SlowFreight,
        };

        // Long steady charge over 200 s (+0.01 bar/s): must NOT warn.
        for (var i = 0; i < 200; i++)
        {
            state.CarPipeMin = 1.0 + i * 0.01;
            engineer.Tick(1.0, state, world);
            Assert.Null(engineer.Note);
        }

        // Now pressure stalls (angle cock shut / compressor dead): warns at 90 s.
        string? firstNote = null;
        for (var i = 0; i < 95; i++)
        {
            engineer.Tick(1.0, state, world);
            if (engineer.Note != null)
            {
                firstNote = engineer.Note;
                engineer.Note = null;
                break;
            }
        }
        Assert.NotNull(firstNote);
        Assert.Contains("angle cock", firstNote);

        // Progress resumes (+0.2 bar), then stalls again later -> warns a second time.
        state.CarPipeMin += 0.2;
        engineer.Tick(1.0, state, world);
        Assert.Null(engineer.Note);
        string? secondNote = null;
        for (var i = 0; i < 95; i++)
        {
            engineer.Tick(1.0, state, world);
            if (engineer.Note != null)
            {
                secondNote = engineer.Note;
                engineer.Note = null;
                break;
            }
        }
        Assert.NotNull(secondNote);
    }

    [Fact]
    public void RestingAfterStallTakesPrecedenceOverDepartureWait()
    {
        var controller = new SpeedController();
        // Stall at full throttle until controller enters Resting.
        for (var i = 0; i < 200 && !controller.Resting; i++)
            controller.Update(new ControlInput
            {
                Speed = 0,
                Target = 5,
                ToStop = 400,
                Dt = 0.5,
                Uphill = 0.02,
            }, SlowFreight);
        Assert.True(controller.Resting);

        // While resting, even with BrakesDragging=true at standstill, must stay held on brakes (not enter WaitingForAir).
        var output = controller.Update(new ControlInput
        {
            Speed = 0.10,
            Target = 5,
            ToStop = 400,
            Dt = 0.2,
            Uphill = 0.02,
            BrakesDragging = true,
        }, SlowFreight);
        Assert.True(controller.Resting);
        Assert.False(controller.WaitingForAir);
        Assert.Equal(0, output.Throttle);
        Assert.Equal(1, output.LocoBrake);
        Assert.Equal(1, output.TrainBrake);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UphillTakeUpPowerPullingForwardReleasesTrainBrakeInsteadOfReapplyLoop(bool slowAir)
    {
        var caps = new ControlCapabilities { HasTrainBrake = true, SlowAir = slowAir };
        var controller = new SpeedController();

        // Stopped on a 1.0% uphill grade with train brakes applied (BrakesDragging = true):
        // TakeUpPower wants 0.20 + 15 * 0.01 = 0.35, but a light train (e.g. DE2 + 2 cars)
        // starts moving forward uphill at ~0.18 throttle before throttle reaches want.
        var input = new ControlInput
        {
            Speed = 0,
            Target = 10,
            ToStop = 400,
            Dt = 0.2,
            Uphill = 0.01,
            BrakesDragging = true,
        };
        var out1 = controller.Update(input, caps);
        Assert.True(controller.DepartureWaiting);
        Assert.True(controller.TakingUpPower);
        Assert.False(controller.RollingDuringAirWait);
        Assert.True(out1.Throttle > 0);

        // Ramp throttle part-way (~0.18, still well below want = 0.35) while train begins creeping forward.
        ControlOutput last = out1;
        for (var i = 0; i < 14; i++)
        {
            input.Speed = i >= 10 ? 0.04 : 0.0;
            last = controller.Update(input, caps);
            Assert.False(controller.RollingDuringAirWait);
        }
        Assert.True(last.Throttle < 0.30, $"expected throttle below want (0.35), got {last.Throttle:F2}");

        // Train pulls forward uphill to 0.30 m/s (> AirWaitRollReapplySpeed = 0.25 m/s) while BrakesDragging is still true:
        // must NOT trip rollReapply ("Stopping before charging"), must release TrainBrake so the pipe charges,
        // and must keep throttle on instead of looping to zero.
        input.Speed = 0.30;
        var pulling = controller.Update(input, caps);
        Assert.False(controller.RollingDuringAirWait);
        Assert.False(controller.TakingUpPower);
        Assert.Equal(0, pulling.TrainBrake);
        Assert.Equal(1, pulling.LocoBrake);
        Assert.True(pulling.Throttle > 0.10, $"expected throttle kept while charging, got {pulling.Throttle:F2}");
        Assert.Equal(0, controller.AirWaitCreep);

        // Once the pipe charges and car brakes release, departureWait clears and normal driving resumes smoothly.
        input.BrakesDragging = false;
        input.Speed = 0.40;
        var driving = controller.Update(input, caps);
        Assert.False(controller.DepartureWaiting);
        Assert.False(controller.RollingDuringAirWait);
        Assert.Equal(0, driving.TrainBrake);
        Assert.Equal(0, driving.LocoBrake);
        Assert.True(driving.Throttle >= pulling.Throttle - 1e-6);
    }

    [Fact]
    public void UphillTakeUpPowerStillReappliesFullBrakesIfRollingBackward()
    {
        var controller = new SpeedController();
        var input = new ControlInput
        {
            Speed = 0,
            Target = 10,
            ToStop = 400,
            Dt = 0.2,
            Uphill = 0.015,
            BrakesDragging = true,
        };
        controller.Update(input, SlowFreight);
        Assert.True(controller.TakingUpPower);

        // Rolling BACKWARD downhill (-0.30 m/s) during an uphill grade start must still trip rollReapply.
        input.Speed = -0.30;
        var rolledBack = controller.Update(input, SlowFreight);
        Assert.True(controller.RollingDuringAirWait);
        Assert.Equal(0, rolledBack.Throttle);
        Assert.Equal(1, rolledBack.TrainBrake);
        Assert.Equal(1, rolledBack.LocoBrake);
    }

    private static (double Stop, double LocoMovingOver, double LocoAtStand) DriveWatchingLoco(SimTrain train, double stopAt, double maxSpeed, ControlCapabilities caps)
    {
        var planner = new SpeedPlanner();
        var model = caps.SlowAir ? new BrakingModel(0.12, 10) : new BrakingModel(0.25, 3);
        var controller = new SpeedController();
        var output = new ControlOutput();
        double time = 0, still = 0, over = 0;
        for (var since = 0.2; time < 3600; time += 0.02, since += 0.02)
        {
            if (since >= 0.2)
            {
                since = 0;
                var used = caps.SlowAir ? Engineer.SlowAirModel(model, controller.AirHolding) : model;
                var target = planner.TargetSpeed(train.Position, maxSpeed, stopAt, used);
                var ahead = planner.TargetSpeed(train.Position + Math.Max(0, train.Speed) * used.Delay, maxSpeed, stopAt, used);
                output = controller.Update(new ControlInput { Speed = train.Speed, Target = target, TargetAhead = ahead, HasTargetAhead = caps.SlowAir, ToStop = stopAt - train.Position, Dt = 0.2 }, caps);
                if (Math.Abs(train.Speed) > 0.3 && output.LocoBrake > controller.Tuning.LocoBrakeWithCars + 1e-9)
                    over += 0.2;
            }
            train.Step(output.Throttle, Math.Max(output.TrainBrake, output.DynamicBrake * 0.6), output.LocoBrake, 0.02);
            still = Math.Abs(train.Speed) < 0.01 && train.Position > 1 ? still + 0.02 : 0;
            if (still > 5)
                break;
        }
        return (train.Position, over, output.LocoBrake);
    }
}
