using System;
using System.Collections.Generic;
using System.Globalization;
using AIEngineer.Core.Driving;
using Xunit;
using Xunit.Abstractions;

namespace AIEngineer.Core.Tests;

public sealed class SandUsageTests
{
    private readonly ITestOutputHelper output;

    public SandUsageTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void PartialSandRequiresAVariableControl()
    {
        Assert.Equal(0f, default(SandControl).Setting(0f));
        Assert.Equal(1f, default(SandControl).Setting(0.25f));
        Assert.Equal(1f, new SandControl(true, 2).Setting(0.25f));
        Assert.Equal(0.25f, new SandControl(false, 1).Setting(0.25f));
        Assert.Equal(0.5f, new SandControl(true, 3).Setting(0.25f));
        Assert.Equal(0.75f, new SandControl(true, 5).Setting(0.6f));
        Assert.Equal(1f, new SandControl(true, 5).Setting(1f));
    }

    [Fact]
    public void RoutineWetBrakingUsesPartialSandUntilSlideOrUrgency()
    {
        var caps = new ControlCapabilities { HasTrainBrake = false };
        var ctrl = new SpeedController();
        var input = new ControlInput { Speed = 6, Target = 5, ToStop = 150, Dt = 0.2, RailAdhesion = 0.60 };
        var routine = ctrl.Update(input, caps);
        Assert.InRange(routine.SandAmount, 0.25f, 0.99f);
        input.WheelSliding = true;
        Assert.Equal(1f, ctrl.Update(input, caps).SandAmount);
        input.WheelSliding = false;
        Assert.Equal(1f, ctrl.Update(input, caps).SandAmount);
        input.Target = 2;
        Assert.Equal(1f, new SpeedController().Update(input, caps).SandAmount);
    }

    private readonly struct LocoSpec
    {
        public readonly string Name;
        public readonly double TotalMass;
        public readonly double MaxForce;
        public readonly double Power;
        public readonly double DryGrip;
        public readonly int Notches; // 0 = continuous (steam)
        public readonly double SandCapacity;
        public readonly double SandRate;
        public readonly double SandCoefMax;

        public LocoSpec(string name, double totalMass, double maxForce, double power, double dryGrip, int notches, double sandCapacity, double sandRate, double sandCoefMax)
        {
            Name = name;
            TotalMass = totalMass;
            MaxForce = maxForce;
            Power = power;
            DryGrip = dryGrip;
            Notches = notches;
            SandCapacity = sandCapacity;
            SandRate = sandRate;
            SandCoefMax = sandCoefMax;
        }
    }

    // Real prefab specs from DerailValley_Data/resources.assets:
    // DE2:  capacity=400, rate=0.5/s (800 s = 13.33 min full box), sandCoeficientMax=2.25
    // S282: capacity=600, rate=0.5/s (1200 s = 20.00 min full box), sandCoeficientMax=1.50
    private static readonly LocoSpec De2Heavy = new("DE2+240t", 280_000, 160_000, 400_000, 74_000, 11, 400, 0.5, 2.25);
    private static readonly LocoSpec De2Snow = new("DE2+140t", 180_000, 160_000, 400_000, 74_000, 11, 400, 0.5, 2.25);
    private static readonly LocoSpec S282Heavy = new("S282+575t", 700_000, 240_000, 1_200_000, 185_000, 0, 600, 0.5, 1.50);
    private static readonly LocoSpec S282Snow = new("S282+375t", 500_000, 240_000, 1_200_000, 185_000, 0, 600, 0.5, 1.50);

    private sealed class SimReport
    {
        public double Duration;
        public double Distance;
        public double SandTotal;
        public double SandUsedUnits;
        public double SandBoxShare;
        public double SandStandingOrBraked;
        public double SandGradeStart;
        public double SandPostSlip;
        public double SandProactiveGrip;
        public double SandUphillLowSpeed;
        public double SandBraking;
        public double SlipSeconds;
        public double PeakSpeed;
        public double StopError;
    }

    private static SimReport RunClimbSim(LocoSpec loco, double grade, double adhesion, double startSpeed, double targetDistance, double brakeReleaseSeconds, double maxSeconds = 300, double initialSandShare = 1.0)
    {
        var train = new SimTrain
        {
            Mass = loco.TotalMass,
            MaxTractiveForce = loco.MaxForce,
            Power = loco.Power,
            Grade = grade,
            Speed = startSpeed,
        };
        var caps = new ControlCapabilities { HasTrainBrake = true, ContinuousThrottle = loco.Notches == 0 };
        var ctrl = new SpeedController();
        var t = ctrl.Tuning;
        var report = new SimReport();

        double sandFlow = 0, wheelslip = 0, cmdThrottle = 0;
        double sandRemaining = loco.SandCapacity * initialSandShare;
        double unsandedLimit = loco.DryGrip * adhesion;
        double sandMax = loco.SandCoefMax;
        double releaseRemaining = brakeReleaseSeconds;
        double lastSlipAt = double.NegativeInfinity;
        double gradeStartEndedAt = double.NegativeInfinity;
        bool wasWaiting = false;

        for (double simTime = 0; simTime < maxSeconds && train.Position < targetDistance; simTime += 0.2)
        {
            var sandCoef = 1.0 + (sandMax - 1.0) * sandFlow;
            var adhesionDrop = 1.0 - 0.5 * wheelslip;
            var limit = unsandedLimit * sandCoef * adhesionDrop;
            var maxForce = Math.Min(train.MaxTractiveForce, train.Power / Math.Max(Math.Abs(train.Speed), 0.5));
            var rawForce = cmdThrottle * maxForce;
            var brakesDragging = releaseRemaining > 0;
            var gripShare = rawForce / Math.Max(1.0, limit);
            var unsandedShare = rawForce / Math.Max(1.0, unsandedLimit);

            var inp = new ControlInput
            {
                Speed = train.Speed,
                Target = 11.0,
                ToStop = targetDistance + 600 - train.Position,
                Dt = 0.2,
                Uphill = grade,
                BrakesDragging = brakesDragging,
                Slipping = wheelslip > 0,
                SlipLevel = wheelslip,
                GripShare = gripShare,
                UnsandedGripShare = unsandedShare,
                RailAdhesion = adhesion,
                SandLevel = sandRemaining / loco.SandCapacity,
            };
            var outp = ctrl.Update(inp, caps);

            if (wasWaiting && !ctrl.WaitingForAir)
                gradeStartEndedAt = simTime;
            wasWaiting = ctrl.WaitingForAir;
            if (inp.Slipping)
                lastSlipAt = simTime;

            // Only release brakes once train brake is commanded off.
            if (brakesDragging && outp.TrainBrake <= 0.01)
                releaseRemaining = Math.Max(0, releaseRemaining - 0.2);

            if (outp.Sand)
            {
                report.SandTotal += 0.2;
                if (ctrl.WaitingForAir || Math.Abs(train.Speed) < 0.05 || outp.TrainBrake > 0.01 || outp.LocoBrake > 0.5)
                    report.SandStandingOrBraked += 0.2;
                if (!ctrl.WaitingForAir && grade >= t.GradeStartFrom && train.Speed < t.GradeStartSandBelow && simTime - gradeStartEndedAt <= t.GradeStartSandFor)
                    report.SandGradeStart += 0.2;
                if (inp.Slipping || simTime - lastSlipAt <= t.SandFor + 0.01)
                    report.SandPostSlip += 0.2;
                if (!ctrl.WaitingForAir && (unsandedShare >= t.GripEaseFrom))
                    report.SandProactiveGrip += 0.2;
                if (!ctrl.WaitingForAir && grade >= t.SandUphillFrom && train.Speed < t.SandUphillBelow && outp.Throttle >= t.SandUphillThrottle)
                    report.SandUphillLowSpeed += 0.2;
            }

            cmdThrottle = loco.Notches > 0 ? Math.Round(outp.Throttle * loco.Notches) / loco.Notches : outp.Throttle;
            for (var k = 0; k < 10; k++)
            {
                const double sub = 0.02;
                var sandTarget = sandRemaining > 0 ? outp.SandAmount : 0.0;
                sandFlow += (sandTarget - sandFlow) * Math.Min(1, sub / 0.5);
                var burned = Math.Min(sandRemaining, sandFlow * loco.SandRate * sub);
                sandRemaining -= burned;
                report.SandUsedUnits += burned;
                sandCoef = 1.0 + (sandMax - 1.0) * sandFlow;
                adhesionDrop = 1.0 - 0.5 * wheelslip;
                limit = unsandedLimit * sandCoef * adhesionDrop;
                maxForce = Math.Min(train.MaxTractiveForce, train.Power / Math.Max(Math.Abs(train.Speed), 0.5));
                var force = cmdThrottle * maxForce;
                var slipTarget = force > limit ? Math.Min(1, (force - limit) / limit) : 0;
                var tau = slipTarget > wheelslip ? 0.5 : 0.1;
                wheelslip += (slipTarget - wheelslip) * Math.Min(1, sub / tau);
                if (wheelslip < 0.01 && slipTarget == 0)
                    wheelslip = 0;
                if (wheelslip > 0)
                    report.SlipSeconds += sub;
                var appliedThrottle = maxForce > 1 ? Math.Min(force, limit) / maxForce : 0;
                // Car brakes hold during releaseRemaining.
                var effectiveTrainBrake = brakesDragging ? Math.Max(outp.TrainBrake, 0.5) : outp.TrainBrake;
                train.Step(appliedThrottle, effectiveTrainBrake, outp.LocoBrake, sub);
            }
            report.Duration = simTime + 0.2;
            if (train.Speed > report.PeakSpeed)
                report.PeakSpeed = train.Speed;
        }
        report.Distance = train.Position;
        report.SandBoxShare = report.SandUsedUnits / loco.SandCapacity;
        return report;
    }

    private static SimReport RunBrakingSim(double adhesion, double initialSpeed = 13.5, double stopDistance = 600)
    {
        var ctrl = new SpeedController();
        var planner = new SpeedPlanner();
        var caps = new ControlCapabilities { HasTrainBrake = false };
        var model = new BrakingModel(0.25 * Math.Max(0.25, adhesion), 3.0);
        var report = new SimReport();
        double pos = 0, speed = initialSpeed, slide = 0;
        for (double simTime = 0; simTime < 180; simTime += 0.2)
        {
            var target = planner.TargetSpeed(pos, initialSpeed, stopDistance, model);
            var outp = ctrl.Update(new ControlInput
            {
                Speed = speed,
                Target = target,
                ToStop = stopDistance - pos,
                Dt = 0.2,
                RailAdhesion = adhesion,
                WheelSliding = slide > 0.01,
                WheelSlideLevel = slide,
                LocoWheelSliding = slide > 0.01,
            }, caps);
            if (outp.Sand)
            {
                report.SandTotal += 0.2;
                report.SandBraking += 0.2;
            }
            for (var k = 0; k < 10; k++)
            {
                var sandMult = 1.0 + 0.4 * outp.SandAmount;
                var limit = adhesion * sandMult * 1.1 * (1.0 - 0.8 * slide);
                var reqDecel = outp.LocoBrake * 1.2;
                if (speed > 0.05 && reqDecel > limit)
                    slide = Math.Min(1.0, slide + 0.08);
                else
                    slide = Math.Max(0.0, slide - 0.15);
                var actualDecel = slide > 0.01 ? reqDecel * (1.0 - 0.6 * slide) : reqDecel;
                var accel = outp.Throttle * 0.6 - actualDecel;
                speed = Math.Max(0, speed + accel * 0.02);
                pos += speed * 0.02;
            }
            report.Duration = simTime + 0.2;
            if (stopDistance - pos <= 2.0 && speed < 0.05)
                break;
        }
        report.Distance = pos;
        report.StopError = pos - stopDistance;
        return report;
    }

    private static (double DrySand, double WetSand) RunHelperSim()
    {
        double Sim(double adhesion)
        {
            var h = new HelperController();
            double sand = 0, throttle = 0;
            float sandAmount = 0f;
            double dryGrip = 74_000, maxForce = 160_000, power = 400_000;
            for (var i = 0; i < 300; i++) // 60 s climb at 4 -> 8 m/s
            {
                var speed = 4.0 + i * (4.0 / 300.0);
                var force = throttle * Math.Min(maxForce, power / speed);
                var unsanded = force / (dryGrip * adhesion);
                var outp = h.Tick(new HelperInput
                {
                    Dt = 0.2,
                    Working = true,
                    WantAhead = true,
                    SameWay = true,
                    Standing = false,
                    LeadThrottle = 0.75,
                    LeadReverser = 1.0,
                    CurrentReverser = 1.0,
                    LocoForwardSpeed = speed,
                    EngineRunning = true,
                    HelperIsSteam = false,
                    LeadIsSteam = true,
                    GripShare = unsanded / (1.0 + 0.5 * sandAmount),
                    UnsandedGripShare = unsanded,
                    RailAdhesion = adhesion,
                });
                throttle = outp.Throttle;
                sandAmount = outp.SandAmount;
                if (outp.Sand)
                    sand += 0.2;
            }
            return sand;
        }
        return (Sim(1.0), Sim(0.50));
    }

    [Fact]
    public void AuditSandUsageBreakdown()
    {
        var cases = new (string Label, LocoSpec Loco, double Grade, double Adhesion, double StartV, double Dist, double BrakeSec)[]
        {
            ("DE2 dry level start", De2Heavy, 0.00, 1.00, 0, 300, 3),
            ("DE2 dry 1% start", De2Heavy, 0.01, 1.00, 0, 300, 4),
            ("DE2 dry 1% running", De2Heavy, 0.01, 1.00, 5, 600, 0),
            ("DE2 dry 2.0% steep", De2Heavy, 0.02, 1.00, 4, 400, 0),
            ("DE2 wet 1% start+climb", De2Heavy, 0.01, 0.50, 0, 400, 4),
            ("DE2 snow 0.8% start", De2Snow, 0.008, 0.30, 0, 300, 4),
            ("S282 dry level start", S282Heavy, 0.00, 1.00, 0, 300, 3),
            ("S282 dry 1% start", S282Heavy, 0.01, 1.00, 0, 300, 4),
            ("S282 dry 1% running", S282Heavy, 0.01, 1.00, 5, 600, 0),
            ("S282 wet 1% start+climb", S282Heavy, 0.01, 0.50, 0, 400, 4),
            ("S282 snow 0.8% start", S282Snow, 0.008, 0.30, 0, 300, 4),
        };
        foreach (var c in cases)
        {
            var r = RunClimbSim(c.Loco, c.Grade, c.Adhesion, c.StartV, c.Dist, c.BrakeSec);
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-26} | dur={1,5:F1}s dist={2,5:F0}m avg={3,4:F1}m/s sand={4,5:F1}s ({5,4:F1}%box) (stand={6,4:F1} grd={7,4:F1} slip={8,4:F1} grip={9,4:F1} uph={10,4:F1}) wheelSlip={11:F1}s",
                c.Label, r.Duration, r.Distance, r.Distance / Math.Max(0.1, r.Duration), r.SandTotal, r.SandBoxShare * 100.0, r.SandStandingOrBraked, r.SandGradeStart, r.SandPostSlip, r.SandProactiveGrip, r.SandUphillLowSpeed, r.SlipSeconds));
        }
        var brkDry = RunBrakingSim(1.0, 13.5, 600);
        var brkWet = RunBrakingSim(0.50, 13.5, 600);
        var brkSnow = RunBrakingSim(0.30, 10.0, 900);
        output.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "Brake stop dry/wet/snow    | dry={0:F1}s(err={1:+0.0;-0.0}m) wet={2:F1}s(err={3:+0.0;-0.0}m) snow={4:F1}s(err={5:+0.0;-0.0}m)",
            brkDry.SandTotal, brkDry.StopError, brkWet.SandTotal, brkWet.StopError, brkSnow.SandTotal, brkSnow.StopError));
        var helper = RunHelperSim();
        output.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "Helper 60s 1% climb        | dry={0:F1}s wet={1:F1}s", helper.DrySand, helper.WetSand));
    }

    [Fact]
    public void NoSandWhileStandingOrHeldByBrakes()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true };
        var ctrl = new SpeedController();

        // Held at a stop on poor rail: no sand when standing.
        var held = ctrl.Update(new ControlInput { Speed = 0, Target = 0, ToStop = 0, Dt = 0.2, Hold = true, RailAdhesion = 0.30 }, caps);
        Assert.False(held.Sand);

        // Taking up power against brakes on a steep wet grade: no sand while standing on brakes (Against and Releasing).
        var takeUpInput = new ControlInput
        {
            Speed = 0,
            Target = 10,
            ToStop = 500,
            Dt = 0.2,
            Uphill = 0.015,
            BrakesDragging = true,
            RailAdhesion = 0.40,
            GripShare = 0.70,
            UnsandedGripShare = 0.70,
        };
        for (var i = 0; i < 40; i++)
        {
            var o = ctrl.Update(takeUpInput, caps);
            Assert.False(o.Sand);
        }

        // PowerCut at standstill on a grade: no sand.
        var powerCut = new SpeedController();
        var pc = powerCut.Update(new ControlInput
        {
            Speed = 0,
            Target = 10,
            ToStop = 500,
            Dt = 0.2,
            Uphill = 0.015,
            PowerCut = true,
            RailAdhesion = 0.40,
            GripShare = 0.95,
            UnsandedGripShare = 0.95,
        }, caps);
        Assert.False(pc.Sand);
    }

    [Fact]
    public void GradeStartSandSkipsDryStartArmsOnceOnPoorRailAndStopsWhenMoving()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true };

        // Dry 1% grade start: releasing brakes with moderate grip (0.70) must not arm grade-start sand.
        var dry = new SpeedController();
        var dryIn = new ControlInput { Speed = 0, Target = 10, ToStop = 500, Dt = 0.2, Uphill = 0.01, BrakesDragging = true, RailAdhesion = 1.0, GripShare = 0.70, UnsandedGripShare = 0.70 };
        for (var i = 0; i < 20; i++)
            Assert.False(dry.Update(dryIn, caps).Sand);
        dryIn.BrakesDragging = false;
        dryIn.Speed = 0.3;
        Assert.False(dry.Update(dryIn, caps).Sand);

        // Poor-rail grade start (adhesion 0.50, unsanded 0.72 on release): arms once on release, holds under 1.0 m/s, stops immediately at >= 1.0 m/s.
        var wet = new SpeedController();
        var wetIn = new ControlInput { Speed = 0, Target = 10, ToStop = 500, Dt = 0.2, Uphill = 0.01, BrakesDragging = true, RailAdhesion = 0.50, GripShare = 0.72, UnsandedGripShare = 0.72 };
        for (var i = 0; i < 20; i++)
            Assert.False(wet.Update(wetIn, caps).Sand);
        wetIn.BrakesDragging = false;
        wetIn.Speed = 0.4;
        Assert.True(wet.Update(wetIn, caps).Sand);
        wetIn.GripShare = 0.60;
        wetIn.UnsandedGripShare = 0.60;
        Assert.True(wet.Update(wetIn, caps).Sand);
        // Once moving past GradeStartSandBelow (1.0 m/s), grade-start sand cancels and does not re-arm if speed dips back below 1.0 m/s.
        wetIn.Speed = 1.1;
        Assert.False(wet.Update(wetIn, caps).Sand);
        wetIn.Speed = 0.6;
        Assert.False(wet.Update(wetIn, caps).Sand);
    }

    [Fact]
    public void FallbackUphillSandOnlyRunsWithoutGripTelemetryAndWhileMoving()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true };
        var ctrl = new SpeedController();
        ControlOutput last = default;

        // With live grip telemetry (UnsandedGripShare = 0.70 < SandGripOn), dry 1.5% uphill does not trigger fallback sand.
        for (var i = 0; i < 60; i++)
            last = ctrl.Update(new ControlInput { Speed = 1.2, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, Uphill = 0.015, GripShare = 0.70, UnsandedGripShare = 0.70 }, caps);
        Assert.False(last.Sand);

        // Without grip telemetry (0) while moving on 1.5% under heavy throttle, fallback sand engages.
        var noTelemetry = new SpeedController();
        for (var i = 0; i < 80; i++)
            last = noTelemetry.Update(new ControlInput { Speed = 1.2, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, Uphill = 0.015 }, caps);
        Assert.True(last.Sand);
        // At standstill (0.0 m/s) without grip telemetry, fallback sand stays off.
        last = noTelemetry.Update(new ControlInput { Speed = 0.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, Uphill = 0.015 }, caps);
        Assert.False(last.Sand);
    }

    [Fact]
    public void BrakingSandKeepsIcyStopProtectionAndRespectsLowSandAndDryRail()
    {
        var caps = new ControlCapabilities { HasTrainBrake = false };
        var ctrl = new SpeedController();

        // Meaningful braking at speed on icy rail (adhesion 0.40) sands proactively.
        var fastIcy = ctrl.Update(new ControlInput { Speed = 8.0, Target = 4.0, ToStop = 200, Dt = 0.2, RailAdhesion = 0.40 }, caps);
        Assert.True(fastIcy.Sand);

        // Low-speed finish on icy rail (> StandingBelow) still sands proactively so final lockup is prevented.
        var crawl = ctrl.Update(new ControlInput { Speed = 0.35, Target = 0.0, ToStop = 2.0, Dt = 0.2, RailAdhesion = 0.40 }, caps);
        Assert.True(crawl.Sand);

        // Once standing (< StandingBelow), braking sand stops.
        var standing = ctrl.Update(new ControlInput { Speed = 0.02, Target = 0.0, ToStop = 0.5, Dt = 0.2, RailAdhesion = 0.40 }, caps);
        Assert.False(standing.Sand);

        // Braking simulations still stop cleanly on wet and snowy rail.
        var brkWet = RunBrakingSim(0.50, 13.5, 600);
        var brkSnow = RunBrakingSim(0.30, 10.0, 900);
        Assert.InRange(brkWet.StopError, -5.0, 5.0);
        Assert.InRange(brkSnow.StopError, -5.0, 10.0);
        Assert.True(brkWet.SandTotal < 32.0, $"wet brake sand {brkWet.SandTotal:F1}s");
        Assert.True(brkSnow.SandTotal < 40.0, $"snow brake sand {brkSnow.SandTotal:F1}s");
    }

    [Fact]
    public void DryStartsAndClimbsCutSandWhileSteepDryAndPoorRailStillMakeIt()
    {
        var de2DryLevel = RunClimbSim(De2Heavy, 0.00, 1.00, 0, 300, 3);
        var de2DryStart = RunClimbSim(De2Heavy, 0.01, 1.00, 0, 300, 4);
        var de2DryRun = RunClimbSim(De2Heavy, 0.01, 1.00, 5, 600, 0);
        var de2DrySteep = RunClimbSim(De2Heavy, 0.02, 1.00, 4, 400, 0);
        var de2Wet = RunClimbSim(De2Heavy, 0.01, 0.50, 0, 400, 4);
        var de2Snow = RunClimbSim(De2Snow, 0.008, 0.30, 0, 300, 4);
        var s282DryLevel = RunClimbSim(S282Heavy, 0.00, 1.00, 0, 300, 3);
        var s282DryStart = RunClimbSim(S282Heavy, 0.01, 1.00, 0, 300, 4);
        var s282DryRun = RunClimbSim(S282Heavy, 0.01, 1.00, 5, 600, 0);
        var s282Wet = RunClimbSim(S282Heavy, 0.01, 0.50, 0, 400, 4);
        var s282Snow = RunClimbSim(S282Snow, 0.008, 0.30, 0, 300, 4);

        Assert.Equal(0, de2DryLevel.SandTotal);
        Assert.Equal(0, de2DryStart.SandTotal);
        Assert.Equal(0, de2DryStart.SandStandingOrBraked);
        Assert.Equal(0, de2DryRun.SandTotal);
        Assert.Equal(0, de2DrySteep.SandTotal);
        Assert.Equal(0, s282DryLevel.SandTotal);
        Assert.Equal(0, s282DryStart.SandTotal);
        Assert.Equal(0, s282DryStart.SandStandingOrBraked);
        Assert.Equal(0, s282DryRun.SandTotal);
        Assert.True(de2DrySteep.Distance >= 395, $"DE2 2% steep only made {de2DrySteep.Distance:F0} m");
        Assert.True(de2Wet.Distance >= 395 && de2Wet.SandTotal < 70 && de2Wet.Duration <= 175 && de2Wet.SlipSeconds == 0,
            $"DE2 wet: {de2Wet.Distance:F0}m, {de2Wet.SandTotal:F1}s, {de2Wet.Duration:F1}s, slip={de2Wet.SlipSeconds:F1}s");
        Assert.True(de2Snow.Distance >= 295 && de2Snow.SandTotal < 50 && de2Snow.Duration <= 145 && de2Snow.SlipSeconds == 0,
            $"DE2 snow: {de2Snow.Distance:F0}m, {de2Snow.SandTotal:F1}s, {de2Snow.Duration:F1}s, slip={de2Snow.SlipSeconds:F1}s");
        Assert.True(s282Wet.Distance >= 395 && s282Wet.SandTotal < 70 && s282Wet.Duration <= 200 && s282Wet.SlipSeconds == 0,
            $"S282 wet: {s282Wet.Distance:F0}m, {s282Wet.SandTotal:F1}s, {s282Wet.Duration:F1}s, slip={s282Wet.SlipSeconds:F1}s");
        Assert.True(s282Snow.Distance >= 295 && s282Snow.SandTotal < 72 && s282Snow.Duration <= 175 && s282Snow.SlipSeconds == 0,
            $"S282 snow: {s282Snow.Distance:F0}m, {s282Snow.SandTotal:F1}s, {s282Snow.Duration:F1}s, slip={s282Snow.SlipSeconds:F1}s");
    }

    [Fact]
    public void PoorRailBurstsDoNotLatchAndHonourCooldownAndLowSandRationing()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true };
        var ctrl = new SpeedController();
        // Ramp to moving road throttle on wet rail.
        for (var i = 0; i < 40; i++)
            ctrl.Update(new ControlInput { Speed = 5.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, RailAdhesion = 0.50, GripShare = 0.40, UnsandedGripShare = 0.40, SandLevel = 0.80 }, caps);

        // Exceeding SandPoorRailGripOn (0.91) fires a 2.0 s burst, then stops during the 6.0 s cooldown floor.
        var burstOn = 0;
        for (var i = 0; i < 40; i++) // 8.0 s total (2.0 s burst + 6.0 s cooldown)
        {
            var o = ctrl.Update(new ControlInput { Speed = 5.0 + i * 0.01, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, RailAdhesion = 0.50, GripShare = 0.60, UnsandedGripShare = 0.92, SandLevel = 0.80 }, caps);
            if (o.Sand)
                burstOn++;
        }
        Assert.InRange(burstOn, 9, 11); // ~2.0 s out of 8.0 s, never latched

        // Below 1/3 box (SandLevel = 0.25): proactive bursts and routine wet braking sand are suppressed.
        var lowCtrl = new SpeedController();
        for (var i = 0; i < 40; i++)
            lowCtrl.Update(new ControlInput { Speed = 5.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, RailAdhesion = 0.50, GripShare = 0.40, UnsandedGripShare = 0.40, SandLevel = 0.25 }, caps);
        Assert.False(lowCtrl.Update(new ControlInput { Speed = 5.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, RailAdhesion = 0.50, GripShare = 0.92, UnsandedGripShare = 0.92, SandLevel = 0.25 }, caps).Sand);

        // Active slip STILL gets sand even below 1/3 box.
        Assert.True(lowCtrl.Update(new ControlInput { Speed = 5.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, RailAdhesion = 0.50, Slipping = true, SlipLevel = 0.3, SandLevel = 0.25 }, caps).Sand);

        // Genuinely stalled train (losing speed uphill against rail grip) STILL gets recovery sand below 1/3 box.
        var stallCtrl = new SpeedController();
        for (var i = 0; i < 30; i++)
            stallCtrl.Update(new ControlInput { Speed = 1.0, Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, Uphill = 0.015, RailAdhesion = 0.50, GripShare = 0.40, UnsandedGripShare = 0.40, SandLevel = 0.25 }, caps);
        var gotRecoverySand = false;
        for (var i = 0; i < 25; i++)
        {
            var o = stallCtrl.Update(new ControlInput { Speed = Math.Max(0.2, 1.0 - i * 0.02), Target = 11, ToStop = double.PositiveInfinity, Dt = 0.2, Uphill = 0.015, RailAdhesion = 0.50, GripShare = 0.85, UnsandedGripShare = 0.85, SandLevel = 0.25 }, caps);
            if (o.Sand)
                gotRecoverySand = true;
        }
        Assert.True(gotRecoverySand);

        // Routine braking on wet rail suppresses proactive sand below 1/3 box, while active wheel slide still sands.
        var brkCtrl = new SpeedController();
        var lightBrkCaps = new ControlCapabilities { HasTrainBrake = false };
        Assert.False(brkCtrl.Update(new ControlInput { Speed = 6.0, Target = 4.5, ToStop = 200, Dt = 0.2, RailAdhesion = 0.50, SandLevel = 0.25 }, lightBrkCaps).Sand);
        Assert.True(brkCtrl.Update(new ControlInput { Speed = 6.0, Target = 4.5, ToStop = 200, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = true, WheelSlideLevel = 0.2, SandLevel = 0.25 }, lightBrkCaps).Sand);
    }

    [Fact]
    public void HelperDoesNotSandWhileStandingOrOnRoutineDryPull()
    {
        var h = new HelperController();
        var inp = new HelperInput
        {
            Dt = 0.2,
            Working = true,
            WantAhead = true,
            SameWay = true,
            Standing = true,
            LeadThrottle = 0.8,
            LeadReverser = 1.0,
            CurrentReverser = 1.0,
            LocoForwardSpeed = 0.0,
            EngineRunning = true,
            LeadIsSteam = true,
            RailAdhesion = 0.40,
            GripShare = 0.90,
            UnsandedGripShare = 0.90,
            SandLevel = 0.80,
        };
        // Standing helper never sands without active slip, even on poor rail.
        Assert.False(h.Tick(inp).Sand);

        // Moving on dry rail: ramp up to road throttle, then check routine heavy pull (0.78) stays off.
        inp.Standing = false;
        inp.LocoForwardSpeed = 5.0;
        inp.RailAdhesion = 1.0;
        inp.GripShare = 0.40;
        inp.UnsandedGripShare = 0.40;
        for (var i = 0; i < 30; i++)
            Assert.False(h.Tick(inp).Sand);
        inp.GripShare = 0.78;
        inp.UnsandedGripShare = 0.78;
        Assert.False(h.Tick(inp).Sand);

        // Moving on poor rail at 0.92 unsanded grip: fires a short burst (2.0 s), then stops during cooldown.
        inp.RailAdhesion = 0.50;
        inp.GripShare = 0.60;
        inp.UnsandedGripShare = 0.92;
        var burstTicks = 0;
        for (var i = 0; i < 40; i++)
        {
            if (h.Tick(inp).Sand)
                burstTicks++;
        }
        Assert.InRange(burstTicks, 9, 11);

        // Below 1/3 box, helper suppresses proactive burst but still sands on active slip.
        var lowH = new HelperController();
        inp.SandLevel = 0.25;
        inp.GripShare = 0.40;
        inp.UnsandedGripShare = 0.40;
        for (var i = 0; i < 20; i++)
            lowH.Tick(inp);
        inp.GripShare = 0.92;
        inp.UnsandedGripShare = 0.92;
        Assert.False(lowH.Tick(inp).Sand);
        inp.Slipping = true;
        inp.SlipLevel = 0.4;
        Assert.True(lowH.Tick(inp).Sand);
    }

    private static (double Distance, double Duration, double SandTotal, double SlipSeconds, CantMove CantMove, int Stalls, double PeakThrottle, double PeakSpeed) RunDe2NonLinearGradeStart(
        double grade, double adhesion = 1.0, double targetDistance = 300, double maxSeconds = 240, double brakeReleaseSeconds = 3.0, double motorHeatLimitSpeed = double.PositiveInfinity, double notch2BaseForce = 70_000)
    {
        // Models DE2's real diesel-electric low-speed torque curve (11 notches, 75 kN dry grip, 2.25x sand):
        // notch 1 (1/11) pulls ~40.7 kN at creep (GripShare ~0.54 <= 0.55),
        // notch 2 (2/11) pulls 70-81 kN (either in the 0.90-0.94 GripMost/SandGripOn gap or over dry grip).
        const double mass = 278_000;
        const double dryGrip = 75_000;
        const double sandMax = 2.25;
        const double sandCap = 400;
        const double sandRate = 0.5;
        var caps = new ControlCapabilities { HasTrainBrake = true, ContinuousThrottle = false };
        var ctrl = new SpeedController();

        double pos = 0, speed = 0, sandFlow = 0, wheelslip = 0, cmdThrottle = 0;
        double sandRemaining = sandCap;
        double releaseRemaining = brakeReleaseSeconds;
        double sandTotal = 0, slipSeconds = 0, peakThrottle = 0, peakSpeed = 0, duration = 0;

        double De2Force(double u, double v)
        {
            if (u <= 0.001)
                return 0;
            if (u < 0.14)
                return 40_700 / (1.0 + 0.15 * Math.Abs(v));
            if (u < 0.23)
                return notch2BaseForce / (1.0 + 0.05 * Math.Abs(v));
            return Math.Min(155_000, 440_000 * u / (0.85 + Math.Abs(v)));
        }

        for (double simTime = 0; simTime < maxSeconds && pos < targetDistance && ctrl.CantMove == CantMove.No; simTime += 0.2)
        {
            var unsandedLimit = dryGrip * adhesion;
            var sandCoef = 1.0 + (sandMax - 1.0) * sandFlow;
            var adhesionDrop = 1.0 - 0.5 * wheelslip;
            var limit = unsandedLimit * sandCoef * adhesionDrop;
            var rawForce = De2Force(cmdThrottle, speed);
            var brakesDragging = releaseRemaining > 0;
            var motorHeat = speed >= motorHeatLimitSpeed && cmdThrottle >= 0.35 ? 109.5 : 70.0;

            var outp = ctrl.Update(new ControlInput
            {
                Speed = speed,
                Target = 40.0 / 3.6,
                ToStop = double.PositiveInfinity,
                Dt = 0.2,
                Uphill = grade,
                BrakesDragging = brakesDragging,
                Slipping = wheelslip > 0,
                SlipLevel = wheelslip,
                GripShare = rawForce / Math.Max(1.0, limit),
                UnsandedGripShare = rawForce / Math.Max(1.0, unsandedLimit),
                RailAdhesion = adhesion,
                MotorHeat = motorHeat,
                SandLevel = sandRemaining / sandCap,
            }, caps);

            if (brakesDragging && outp.TrainBrake <= 0.01)
                releaseRemaining = Math.Max(0, releaseRemaining - 0.2);
            if (outp.Sand)
                sandTotal += 0.2;

            cmdThrottle = Math.Round(outp.Throttle * 11.0) / 11.0;
            if (cmdThrottle > peakThrottle)
                peakThrottle = cmdThrottle;

            for (var k = 0; k < 10; k++)
            {
                const double sub = 0.02;
                var sandTarget = sandRemaining > 0 ? outp.SandAmount : 0.0;
                sandFlow += (sandTarget - sandFlow) * Math.Min(1, sub / 0.5);
                sandRemaining = Math.Max(0, sandRemaining - sandFlow * sandRate * sub);
                sandCoef = 1.0 + (sandMax - 1.0) * sandFlow;
                adhesionDrop = 1.0 - 0.5 * wheelslip;
                limit = unsandedLimit * sandCoef * adhesionDrop;

                var force = De2Force(cmdThrottle, speed);
                var slipTarget = force > limit ? Math.Min(1, (force - limit) / limit) : 0;
                var tau = slipTarget > wheelslip ? 0.5 : 0.1;
                wheelslip += (slipTarget - wheelslip) * Math.Min(1, sub / tau);
                if (wheelslip < 0.01 && slipTarget == 0)
                    wheelslip = 0;
                if (wheelslip > 0)
                    slipSeconds += sub;

                var tractive = Math.Min(force, limit);
                var gravity = mass * 9.81 * grade;
                var rolling = mass * 0.001;
                var effectiveTrainBrake = brakesDragging ? Math.Max(outp.TrainBrake, 0.5) : outp.TrainBrake;
                var brakeForce = (effectiveTrainBrake * 220_000 + outp.LocoBrake * 60_000);
                var net = tractive - gravity - Math.Sign(speed) * rolling;
                if (Math.Abs(speed) < 0.01)
                {
                    var staticNet = tractive - gravity;
                    if (Math.Abs(staticNet) <= brakeForce + rolling)
                        net = 0;
                    else
                        net = staticNet - Math.Sign(staticNet) * (brakeForce + rolling);
                }
                else
                {
                    net -= Math.Sign(speed) * brakeForce;
                }
                speed += (net / mass) * sub;
                pos += speed * sub;
            }

            duration = simTime + 0.2;
            if (speed > peakSpeed)
                peakSpeed = speed;
        }

        return (pos, duration, sandTotal, slipSeconds, ctrl.CantMove, ctrl.Stalls, peakThrottle, peakSpeed);
    }

    [Fact]
    public void De2DryGradeStartsClearNotchOneHumpWithoutStallingOrLatchingSand()
    {
        var road19 = RunDe2NonLinearGradeStart(0.0148, targetDistance: 300, maxSeconds: 200);
        var road19Slip = RunDe2NonLinearGradeStart(0.0148, targetDistance: 300, maxSeconds: 200, notch2BaseForce: 81_000);
        var road10 = RunDe2NonLinearGradeStart(0.0156, targetDistance: 100, maxSeconds: 120);
        var road3HeatLimited = RunDe2NonLinearGradeStart(0.0185, targetDistance: 300, maxSeconds: 260, motorHeatLimitSpeed: 1.25);

        output.WriteLine($"Road19 (1.48% deadzone): dist={road19.Distance:F0}m dur={road19.Duration:F1}s sand={road19.SandTotal:F1}s slip={road19.SlipSeconds:F1}s cantMove={road19.CantMove} stalls={road19.Stalls} peakThr={road19.PeakThrottle:F2} peakV={road19.PeakSpeed * 3.6:F1}km/h");
        output.WriteLine($"Road19 (1.48% slip):     dist={road19Slip.Distance:F0}m dur={road19Slip.Duration:F1}s sand={road19Slip.SandTotal:F1}s slip={road19Slip.SlipSeconds:F1}s cantMove={road19Slip.CantMove} stalls={road19Slip.Stalls} peakThr={road19Slip.PeakThrottle:F2} peakV={road19Slip.PeakSpeed * 3.6:F1}km/h");
        output.WriteLine($"Road10 (1.56%):          dist={road10.Distance:F0}m dur={road10.Duration:F1}s sand={road10.SandTotal:F1}s slip={road10.SlipSeconds:F1}s cantMove={road10.CantMove} stalls={road10.Stalls} peakThr={road10.PeakThrottle:F2} peakV={road10.PeakSpeed * 3.6:F1}km/h");
        output.WriteLine($"Road3  (1.85% heat):     dist={road3HeatLimited.Distance:F0}m dur={road3HeatLimited.Duration:F1}s sand={road3HeatLimited.SandTotal:F1}s slip={road3HeatLimited.SlipSeconds:F1}s cantMove={road3HeatLimited.CantMove} stalls={road3HeatLimited.Stalls} peakThr={road3HeatLimited.PeakThrottle:F2} peakV={road3HeatLimited.PeakSpeed * 3.6:F1}km/h");

        Assert.Equal(CantMove.No, road19.CantMove);
        Assert.True(road19.Distance >= 295, $"Road 19 stalled: {road19.Distance:F0}m in {road19.Duration:F1}s, peakThr={road19.PeakThrottle:F2}, sand={road19.SandTotal:F1}s");
        Assert.True(road19.SandTotal < 25, $"Road 19 over-sanded: {road19.SandTotal:F1}s");
        Assert.Equal(CantMove.No, road19Slip.CantMove);
        Assert.True(road19Slip.Distance >= 295, $"Road 19 slip stalled: {road19Slip.Distance:F0}m in {road19Slip.Duration:F1}s, sand={road19Slip.SandTotal:F1}s");
        Assert.True(road19Slip.SandTotal < 25, $"Road 19 slip over-sanded: {road19Slip.SandTotal:F1}s");
        Assert.Equal(0, road10.Stalls);
        Assert.True(road10.Distance >= 98, $"Road 10 stalled: {road10.Distance:F0}m in {road10.Duration:F1}s, stalls={road10.Stalls}");
        Assert.True(road3HeatLimited.Distance >= 295, $"Road 3 stalled: {road3HeatLimited.Distance:F0}m");
        Assert.True(road3HeatLimited.SandTotal < 40, $"Road 3 dry heat-limited climb latched sand for {road3HeatLimited.SandTotal:F1}s");
    }

    [Fact]
    public void PoorRailDoesNotClearSlipCeilingOnContinuousSand()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true, ContinuousThrottle = false };
        var ctrl = new SpeedController();
        // Ramp throttle on snowdrift rail (adhesion 0.30).
        for (var i = 0; i < 20; i++)
            ctrl.Update(new ControlInput { Speed = 0.4, Target = 11, ToStop = 600, Dt = 0.2, RailAdhesion = 0.30, GripShare = 0.40, UnsandedGripShare = 0.40, SandLevel = 0.90 }, caps);
        // Trigger GripMost (> 0.90) to establish slipCeiling + slipUntil.
        var backed = ctrl.Update(new ControlInput { Speed = 0.4, Target = 11, ToStop = 600, Dt = 0.2, RailAdhesion = 0.30, GripShare = 0.95, UnsandedGripShare = 0.95, SandLevel = 0.90 }, caps);
        var ceilingThrottle = backed.Throttle;
        // Stall long enough (3.0 s) on poor rail to enter continuousSand, then feed low sanded GripShare after priming (> 0.6 s).
        for (var i = 0; i < 20; i++)
            ctrl.Update(new ControlInput { Speed = 0.4, Target = 11, ToStop = 600, Dt = 0.2, RailAdhesion = 0.30, GripShare = 0.45, UnsandedGripShare = 0.85, SandLevel = 0.90 }, caps);
        var afterPrime = ctrl.Update(new ControlInput { Speed = 0.4, Target = 11, ToStop = 600, Dt = 0.2, RailAdhesion = 0.30, GripShare = 0.40, UnsandedGripShare = 0.85, SandLevel = 0.90 }, caps);
        // On poor rail, slipCeiling must recover gradually (not snap to 1.0 like dry rail).
        Assert.True(afterPrime.Sand);
        Assert.True(afterPrime.Throttle < ceilingThrottle + 0.15, $"Expected gradual slipCeiling recovery on poor rail, got throttle={afterPrime.Throttle:F2} vs ceiling={ceilingThrottle:F2}");
    }

    [Fact]
    public void SnowBrakingSandRestoredWhileDryRailAndLowSandUnchanged()
    {
        var caps = new ControlCapabilities { HasTrainBrake = true, ContinuousThrottle = false };

        // 1. Snow (adhesion 0.30) and wet (< 0.70): proactive braking sand triggers on crawl, HoldStopped roll-in,
        //    and moderate braking (> 0.20 loco / > 0.30 train), and post-slide sand holds for 5 s.
        var snowCtrl = new SpeedController();
        var snowCrawl = snowCtrl.Update(new ControlInput { Speed = 0.35, Target = 0.0, ToStop = 2.0, Dt = 0.2, RailAdhesion = 0.30, SandLevel = 0.90 }, caps);
        Assert.Equal(1f, snowCrawl.SandAmount);

        var snowHold = new SpeedController().Update(new ControlInput { Speed = 0.20, Target = 0.0, ToStop = 1.5, Dt = 0.2, RailAdhesion = 0.30, SandLevel = 0.90 }, caps);
        Assert.True(snowHold.Sand);

        var wetBoundary = new SpeedController().Update(new ControlInput { Speed = 6.0, Target = 3.0, ToStop = 150, Dt = 0.2, RailAdhesion = 0.68, SandLevel = 0.90 }, caps);
        Assert.True(wetBoundary.Sand);

        // Post-slide brakeSandUntil holds for 5 s on snow (still on at +3.0 s after slide clears, even on light brake).
        var snowSlide = new SpeedController();
        snowSlide.Update(new ControlInput { Speed = 6.0, Target = 4.0, ToStop = 150, Dt = 0.2, RailAdhesion = 0.30, WheelSliding = true, WheelSlideLevel = 0.4, SandLevel = 0.90 }, caps);
        ControlOutput after3s = default;
        for (var i = 0; i < 15; i++)
            after3s = snowSlide.Update(new ControlInput { Speed = 5.0, Target = 4.8, ToStop = 150, Dt = 0.2, RailAdhesion = 0.30, SandLevel = 0.25 }, caps);
        Assert.Equal(1f, after3s.SandAmount);

        // 2. Low-sand rationing (< 1/3 box) still suppresses non-urgent HoldStopped and routine braking sand on snow.
        var lowHold = new SpeedController().Update(new ControlInput { Speed = 0.20, Target = 0.0, ToStop = 1.5, Dt = 0.2, RailAdhesion = 0.30, SandLevel = 0.25 }, caps);
        Assert.False(lowHold.Sand);

        // 3. Dry rail (1.0) and adhesion == 0.70 boundary are unchanged: no proactive braking or HoldStopped sand,
        //    and post-slide brakeSandUntil stays at SandFor (2 s, off by +2.4 s).
        var dryBrake = new SpeedController().Update(new ControlInput { Speed = 8.0, Target = 4.0, ToStop = 200, Dt = 0.2, RailAdhesion = 1.0, SandLevel = 0.90 }, caps);
        Assert.False(dryBrake.Sand);
        var atBoundary = new SpeedController().Update(new ControlInput { Speed = 8.0, Target = 4.0, ToStop = 200, Dt = 0.2, RailAdhesion = 0.70, SandLevel = 0.90 }, caps);
        Assert.False(atBoundary.Sand);
        var dryHold = new SpeedController().Update(new ControlInput { Speed = 0.20, Target = 0.0, ToStop = 1.5, Dt = 0.2, RailAdhesion = 1.0, SandLevel = 0.90 }, caps);
        Assert.False(dryHold.Sand);

        var drySlide = new SpeedController();
        drySlide.Update(new ControlInput { Speed = 6.0, Target = 4.0, ToStop = 150, Dt = 0.2, RailAdhesion = 1.0, WheelSliding = true, WheelSlideLevel = 0.4, SandLevel = 0.90 }, caps);
        ControlOutput dryAfter24 = default;
        for (var i = 0; i < 12; i++)
            dryAfter24 = drySlide.Update(new ControlInput { Speed = 5.0, Target = 4.8, ToStop = 150, Dt = 0.2, RailAdhesion = 1.0, SandLevel = 0.90 }, caps);
        Assert.False(dryAfter24.Sand);
    }
}
