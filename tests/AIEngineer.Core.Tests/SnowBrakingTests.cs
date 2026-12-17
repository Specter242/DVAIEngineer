using AIEngineer.Core.Driving;
using AIEngineer.Core.Tracks;
using Xunit;

namespace AIEngineer.Core.Tests;

/// <summary>
/// Braking on slippery rail: the brake feels for the rail above the adhesion
/// cap until a wheel slides, then stays under where the slide began; dry rail
/// keeps its cap; snowy downgrades are taken slower.
/// </summary>
public class SnowBrakingTests
{
    private static readonly ControlCapabilities Caps = new() { HasTrainBrake = true, ContinuousThrottle = false };

    // 6 m/s over the target, far from any stop: urgent, the brake wanted is all of it.
    private static ControlInput Over(double adhesion, bool sliding = false) => new()
    {
        Speed = 12,
        Target = 6,
        ToStop = 500,
        Dt = 0.2,
        RailAdhesion = adhesion,
        SandLevel = 0.9,
        WheelSliding = sliding,
        WheelSlideLevel = sliding ? 0.5 : 0,
    };

    private static double Run(SpeedController ctrl, ControlInput input, double seconds)
    {
        var output = default(ControlOutput);
        for (var t = 0.0; t < seconds - 1e-9; t += input.Dt)
            output = ctrl.Update(input, Caps);
        return output.TrainBrake;
    }

    [Fact]
    public void OnSnowTheBrakeRisesAboveTheCapWhileNoWheelSlides()
    {
        var ctrl = new SpeedController();
        var first = Run(ctrl, Over(0.20), 0.2);
        // 0.19.0's cap at adhesion 0.20: 0.32, 0.52 when urgent.
        Assert.InRange(first, 0.50, 0.54);
        var later = Run(ctrl, Over(0.20), 5.0);
        Assert.True(later > 0.75, $"after 5 s the brake was {later:F2}");
        Assert.Equal(1.0, Run(ctrl, Over(0.20), 5.0), 3);
    }

    [Fact]
    public void AfterASlideTheBrakeStaysUnderWhereItBegan()
    {
        var ctrl = new SpeedController();
        var before = Run(ctrl, Over(0.20), 3.0);
        Assert.True(before > 0.60, $"the brake had reached {before:F2}");
        ctrl.Update(Over(0.20, sliding: true), Caps);
        var after = Run(ctrl, Over(0.20), 5.0);
        Assert.True(after <= before - 0.10 + 1e-6, $"before the slide {before:F2}, after {after:F2}");
        Assert.True(after > before - 0.30, $"the brake fell to {after:F2} from {before:F2}");
    }

    [Fact]
    public void DownASnowyGradeStillGainingTheBrakeGoesPastWhereItSlid()
    {
        var ctrl = new SpeedController();
        var down = Over(0.20);
        down.Uphill = -0.02;
        var before = Run(ctrl, down, 3.0);
        var sliding = down;
        sliding.WheelSliding = true;
        sliding.WheelSlideLevel = 0.5;
        ctrl.Update(sliding, Caps);
        var after = Run(ctrl, down, 2.0);
        Assert.Equal(before + 0.15, after, 2);

        // On the level the same slide backs the brake off.
        var level = new SpeedController();
        var levelBefore = Run(level, Over(0.20), 3.0);
        level.Update(Over(0.20, sliding: true), Caps);
        Assert.True(Run(level, Over(0.20), 2.0) <= levelBefore - 0.10 + 1e-6);
    }

    [Fact]
    public void StockTrainTakesUpBrakeBeforeSpeedRunsAwayOnSnow()
    {
        var down = Over(0.30);
        down.Speed = down.Target + 0.2;
        down.Uphill = -0.025;
        var ctrl = new SpeedController();
        var first = ctrl.Update(down, Caps);
        Assert.True(first.TrainBrake > 0.30 && first.Sand);
        Assert.Equal(0, first.Throttle);

        // A small dip below the target shouldn't dump the brake on a descent.
        down.Speed = down.Target - 0.05;
        Assert.True(ctrl.Update(down, Caps).TrainBrake > 0.30);
        down.Speed = down.Target - 0.5;
        Assert.Equal(0, ctrl.Update(down, Caps).TrainBrake);
    }

    [Theory]
    [InlineData(0.30, -0.005, false, true, 0)]
    [InlineData(0.30, 0.025, false, true, 0)]
    [InlineData(0.35, -0.025, false, true, 0)]
    [InlineData(0.30, -0.025, false, false, 0)]
    // Slow air already takes a set ahead of the grade, capped at 0.15 + 0.85 * adhesion.
    [InlineData(0.30, -0.025, true, true, 0.405)]
    public void OtherTrainsKeepTheirExistingBrakeApplication(double adhesion,
        double uphill, bool slowAir, bool hasTrainBrake, double expected)
    {
        var input = Over(adhesion);
        input.Speed = input.Target + 0.2;
        input.Uphill = uphill;
        var caps = Caps;
        caps.HasTrainBrake = hasTrainBrake;
        caps.SlowAir = slowAir;
        var output = new SpeedController().Update(input, caps);
        Assert.Equal(0, output.LocoBrake);
        Assert.Equal(expected, output.TrainBrake, 6);
    }

    [Fact]
    public void SandedEngineCanHelpSlidingCarsButReleasesIfItSlidesToo()
    {
        var down = Over(0.20, sliding: true);
        down.Speed = down.Target + 0.5;
        down.Uphill = -0.03;
        var ctrl = new SpeedController();
        var help = ctrl.Update(down, Caps);
        Assert.True(help.Sand);
        Assert.True(help.LocoBrake > help.TrainBrake);

        down.LocoWheelSliding = true;
        Assert.True(ctrl.Update(down, Caps).LocoBrake < help.LocoBrake);
        down.LocoWheelSliding = false;
        down.SandLevel = 0.05;
        Assert.Equal(0, ctrl.Update(down, Caps).LocoBrake);
    }

    [Fact]
    public void SandedLocoTakesMoreBrakeBeforeFullTrainHoldOnASnowyDescent()
    {
        var ctrl = new SpeedController();
        var approach = new ControlInput
        {
            Target = 0.25, ToStop = 1.7, Uphill = -0.0295, RailAdhesion = 0.30, Dt = 0.2,
        };
        foreach (var speed in new[] { 0.23, 0.11, 0.07, Engineer.StandingSpeed })
        {
            approach.Speed = speed;
            var rolling = ctrl.Update(approach, Caps);
            Assert.InRange(rolling.TrainBrake, 0.60, 0.67);
            Assert.Equal(1, rolling.LocoBrake);
            Assert.True(rolling.Sand);
            Assert.Equal(speed < 0.1, rolling.FinishGradeStop);
            Assert.Equal(0, rolling.Throttle);
        }
        approach.Speed = 0.02;
        var hold = ctrl.Update(approach, Caps);
        Assert.False(hold.FinishGradeStop);
        Assert.Equal(1, hold.TrainBrake);
        Assert.Equal(1, hold.LocoBrake);
        approach.Speed = 0.20;
        approach.Hold = true;
        Assert.Equal(1, ctrl.Update(approach, Caps).TrainBrake);
    }

    [Fact]
    public void RestoreOnlyBrakeForceLostToTheStockTaperOnGrippingWheels()
    {
        var ctrl = new SpeedController();
        var input = new ControlInput
        {
            Speed = 0.07, ToStop = 1, Target = 0.2, Uphill = -0.03, RailAdhesion = 0.30, Dt = 0.2,
        };
        var stop = ctrl.Update(input, Caps);
        // At 0.07 m/s, 30% of the measured 500 N is lost over this 0.2 s tick.
        Assert.Equal(-30f, stop.GradeStopImpulse(0.07f, 1000, 500, 0.2f), 3);
        Assert.Equal(30f, stop.GradeStopImpulse(-0.07f, 1000, 500, 1f), 3);
        Assert.Equal(-10f, stop.GradeStopImpulse(0.01f, 1000, 500, 0.2f), 3);
        Assert.Equal(0, stop.GradeStopImpulse(0.1f, 1000, 500, 0.2f));
        Assert.Equal(0, stop.GradeStopImpulse(0.07f, 1000, 0, 0.2f));
        input.WheelSliding = true;
        input.WheelSlideLevel = 1;
        Assert.False(ctrl.Update(input, Caps).FinishGradeStop);
        input.WheelSliding = false;
        input.Uphill = 0;
        Assert.False(ctrl.Update(input, Caps).FinishGradeStop);
        input.Uphill = -0.03;
        input.RailAdhesion = 0.5;
        Assert.False(ctrl.Update(input, Caps).FinishGradeStop);
    }

    [Fact]
    public void DeepSnowLengthensTheApproachOnlyWhenTravelingDownhill()
    {
        var b = new TrackGraphBuilder();
        b.AddTrack(1200, new MapPoint(0, 0), new MapPoint(1200, 0));
        var world = new FakeWorld(b.Build());
        var train = new NetworkTrain(world, new TrackPosition(0, 630), TrackDirection.Forward, 60);
        double Target(bool towardA, double rise, double adhesion)
        {
            var eng = new Engineer();
            eng.SetWaypoints();
            eng.Enqueue(new Waypoint(new TrackPosition(0, towardA ? 780 : 420)));
            var state = train.State();
            state.RiseTowardA = rise;
            state.RailAdhesion = adhesion;
            state.SpeedTowardA = towardA ? 4 : -4;
            eng.Tick(0.2, state, world);
            return eng.TargetSpeed;
        }
        var down = Target(true, -0.03, 0.20);
        Assert.InRange(down, 2.5, 2.8);
        Assert.Equal(down, Target(false, 0.03, 0.20), 6);
        Assert.True(Target(true, 0.03, 0.20) > down + 1);
        Assert.True(Target(true, -0.03, 0.30) > down + 1);
    }

    [Fact]
    public void LoadedTrainSlowsBeforeTheDescentSteepensNearTheMark()
    {
        // Road 19 steepens during the approach. Approximate stock air with
        // a one-second lag, the DE2's notches and a slide above notch seven.
        const double dt = 0.2;
        var ctrl = new SpeedController();
        var curve = new BrakingModel(0.25 * 0.30, 4);
        double distance = 360, speed = 7.5, handle = 0;
        for (var tick = 0; tick < 800 && speed > 0.1; tick++)
        {
            double grade = distance > 210 ? 0.012 : 0.026;
            var target = Math.Min(Engineer.SnowDowngradeSpeed(0.30, grade), curve.SpeedToMeet(0, distance));
            var output = ctrl.Update(new ControlInput
            {
                Speed = speed, Target = target, ToStop = distance, Uphill = -grade,
                RailAdhesion = 0.30, Dt = dt, FinalDeceleration = 0.15,
            }, Caps);
            var notch = Math.Round(output.TrainBrake * 11);
            handle += dt * (notch / 11 - handle);
            Assert.True(handle < 0.69 || speed < 0.5, $"slide at {distance:F1} m, {speed:F1} m/s");
            speed = Math.Max(0, speed + dt * (9.81 * grade - 0.02 - 0.85 * Math.Max(0, handle - 0.2)));
            distance -= speed * dt;
        }
        Assert.InRange(speed, 0, 0.1);
        Assert.InRange(distance, -3, 3);
    }

    [Fact]
    public void OnSnowAFlickerOfSlideIsNotASlide()
    {
        var ctrl = new SpeedController();
        var before = Run(ctrl, Over(0.20), 3.0);
        var flicker = Over(0.20, sliding: true);
        flicker.WheelSlideLevel = 0.01;
        ctrl.Update(flicker, Caps);
        Assert.True(Run(ctrl, Over(0.20), 1.0) > before, "a slide of 0.01 backed the brake off");

        // On dry rail every slide counts, as before.
        var dry = new SpeedController();
        dry.Update(new ControlInput { Speed = 12, Target = 6, ToStop = 500, Dt = 0.2, RailAdhesion = 1.0, WheelSliding = true, WheelSlideLevel = 0.01 }, Caps);
        Assert.True(Run(dry, Over(1.0), 0.4) < Run(new SpeedController(), Over(1.0), 0.4));
    }

    [Fact]
    public void OnlyRailUnderThirtyFiveHundredthsIsSnow()
    {
        Assert.Equal(0.35, SpeedController.SnowAdhesion);
        // 0.34: the brake feels above the cap; 0.35 and 0.40 keep 0.19.0's cap.
        var snow = new SpeedController();
        Assert.True(Run(snow, Over(0.34), 10.0) > Run(new SpeedController(), Over(0.34), 0.2) + 0.1);
        foreach (var adhesion in new[] { 0.35, 0.40 })
        {
            var ctrl = new SpeedController();
            var first = Run(ctrl, Over(adhesion), 0.2);
            Assert.Equal(first, Run(ctrl, Over(adhesion), 10.0), 6);
        }
    }

    [Fact]
    public void LongAfterASlideTheBrakeFeelsHigherAgain()
    {
        var ctrl = new SpeedController();
        var before = Run(ctrl, Over(0.20), 3.0);
        ctrl.Update(Over(0.20, sliding: true), Caps);
        var soon = Run(ctrl, Over(0.20), 4.0);
        Assert.True(soon <= before - 0.10 + 1e-6, $"4 s after the slide {soon:F2}, slid at {before:F2}");
        var later = Run(ctrl, Over(0.20), 15.0);
        Assert.True(later > before, $"15 s on the brake was {later:F2}, slid at {before:F2}");
    }

    [Fact]
    public void DryAndWetRailKeepTheirBrake()
    {
        foreach (var adhesion in new[] { 0.0, 0.35, 0.40, 0.5, 0.6, 0.9, 1.0 })
        {
            var ctrl = new SpeedController();
            var first = Run(ctrl, Over(adhesion), 0.2);
            Assert.Equal(first, Run(ctrl, Over(adhesion), 10.0), 6);
        }
    }

    [Fact]
    public void ANewApplicationFeelsForTheRailAfresh()
    {
        var ctrl = new SpeedController();
        var slid = Run(ctrl, Over(0.20), 3.0);
        ctrl.Update(Over(0.20, sliding: true), Caps);
        Run(ctrl, Over(0.20), 2.0);
        // Under the target, brakes off for 12 s.
        Run(ctrl, new ControlInput { Speed = 5, Target = 6, ToStop = 500, Dt = 0.2, RailAdhesion = 0.20, SandLevel = 0.9 }, 12.0);
        var again = Run(ctrl, Over(0.20), 6.0);
        Assert.True(again > slid, $"the new application reached {again:F2}, under the {slid:F2} that slid before");
    }

    [Theory]
    [InlineData(0.20, 0.005, double.PositiveInfinity)]
    [InlineData(0.20, 0.010, 30.0)]
    [InlineData(0.20, 0.0211, 18.9)]
    [InlineData(0.30, 0.030, 15.0)]
    [InlineData(0.34, 0.020, 20.0)]
    [InlineData(0.35, 0.020, double.PositiveInfinity)]
    [InlineData(0.40, 0.020, double.PositiveInfinity)]
    [InlineData(0.50, 0.030, double.PositiveInfinity)]
    [InlineData(1.00, 0.030, double.PositiveInfinity)]
    public void SnowyDowngradesAreTakenSlower(double adhesion, double downhill, double kmh)
    {
        var limit = Engineer.SnowDowngradeSpeed(adhesion, downhill);
        if (double.IsPositiveInfinity(kmh))
            Assert.True(double.IsPositiveInfinity(limit));
        else
            Assert.Equal(kmh, limit * 3.6, 1);
    }
}
