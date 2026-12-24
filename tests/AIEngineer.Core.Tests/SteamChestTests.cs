using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

/// <summary>A steam start up a grade on the chest (#251).</summary>
public class SteamChestTests
{
    private static readonly ControlCapabilities Freight = new() { HasTrainBrake = true };

    /// <summary>
    /// A steam loco held against its brakes: standing, its regulator fills the chest
    /// toward the boiler's pressure, nothing drawing on it, and the chest's pressure
    /// pulls (here 16.8 kN a bar on a rail that holds 150 kN, so a full chest would
    /// spin the wheels at 150 % of the rail's grip).
    /// </summary>
    private sealed class StandingSteam
    {
        public const double Feed = 13.4;
        public const double PerBar = 16_800;
        public double Grip = 150_000;
        public double Chest;

        public ControlInput Input(double mass, double uphill, bool dragging) => new()
        {
            Speed = 0, Target = 5, ToStop = 500, Dt = 0.2, BrakesDragging = dragging, Uphill = uphill,
            ChestKnown = true, ChestPressure = Chest + 1, FeedPressure = Feed + 1,
            TrainMass = mass, GripForce = Grip,
            GripShare = Chest * PerBar / Grip,
        };

        public void Step(double regulator, double dt) => Chest += 3 * regulator * (Feed - Chest) * dt;
    }

    [Fact]
    public void WhereTheRailCantHoldTheTrainItKeepsTheBrakesOnAndSaysSo()
    {
        var loco = new StandingSteam { Grip = 120_000 };
        var controller = new SpeedController();
        // 574 t on 2.1 %: 130 kN to hold, more than the wet rail's 120 kN.
        ControlOutput output = default;
        for (var i = 0; i < 5; i++)
        {
            output = controller.Update(loco.Input(574_000, 0.021, dragging: true), Freight);
            Assert.Equal(CantMove.No, controller.CantMove);
        }
        for (var i = 0; i < 10; i++)
            output = controller.Update(loco.Input(574_000, 0.021, dragging: true), Freight);
        Assert.Equal(CantMove.RailWontHold, controller.CantMove);
        Assert.Equal(0, output.Throttle);
        Assert.Equal(1, output.LocoBrake);
        Assert.True(output.TrainBrake > 0.4, $"train brake {output.TrainBrake:F2}");
        Assert.False(output.Sand);
    }

    [Fact]
    public void ItWantsRoomUnderTheRailsGripNotJustEnoughToStand()
    {
        // 130 kN to hold where the rail holds 150 kN: 87 %, more than the 80 % it wants, sand or none.
        var loco = new StandingSteam();
        var controller = new SpeedController();
        for (var i = 0; i < 20; i++)
            controller.Update(loco.Input(574_000, 0.021, dragging: true), Freight);
        Assert.Equal(CantMove.RailWontHold, controller.CantMove);
        // 115 kN where it holds 150 kN: 77 %, it tries.
        var lighter = new SpeedController();
        for (var i = 0; i < 20; i++)
            lighter.Update(loco.Input(510_000, 0.021, dragging: true), Freight);
        Assert.Equal(CantMove.No, lighter.CantMove);
    }

    [Fact]
    public void ItTakesUpTheChestTheGradeNeedsShutsTheRegulatorAndKeepsItShutWhileTheBrakesComeOff()
    {
        var loco = new StandingSteam();
        var controller = new SpeedController();
        // 300 t on 2 %: 65 kN holds it; it takes up 85 kN, about 5 bar, not the boiler's 13.4.
        ControlOutput output = default;
        double peak = 0, released = double.NaN;
        for (var time = 0.0; time < 60; time += 0.2)
        {
            output = controller.Update(loco.Input(300_000, 0.02, dragging: true), Freight);
            peak = System.Math.Max(peak, output.Throttle);
            if (double.IsNaN(released) && output.TrainBrake == 0)
                released = loco.Chest;
            loco.Step(output.Throttle, 0.2);
        }
        Assert.False(double.IsNaN(released), $"never let the brakes off; chest {loco.Chest:F1} bar");
        Assert.Equal(0, output.Throttle);
        Assert.Equal(1, output.LocoBrake);
        Assert.InRange(loco.Chest * StandingSteam.PerBar, 70_000, 0.9 * loco.Grip);
        Assert.InRange(released * StandingSteam.PerBar, 0.9 * 70_000, 0.9 * loco.Grip);
        // The cars free and the train moving: the regulator goes back to where it took the chest up.
        var moving = loco.Input(300_000, 0.02, dragging: false);
        moving.Speed = 0.1;
        output = controller.Update(moving, Freight);
        Assert.True(output.Throttle > 0 && output.Throttle <= peak + 0.05, $"throttle {output.Throttle:F2}, took up at {peak:F2}");
        Assert.Equal(0, output.LocoBrake);
    }

    [Fact]
    public void ASteamCutStillGainingGroundDoesNotRestShortOfAReversal()
    {
        var controller = new SpeedController();
        var caps = new ControlCapabilities { HasTrainBrake = true, SlowAir = true, ContinuousThrottle = true };
        var input = new StandingSteam { Chest = 5 }.Input(180_000, 0.018, dragging: false);
        input.Target = 1.2;
        input.ToStop = 13;
        input.Speed = 0.08;
        for (var i = 0; i < 220; i++)
        {
            var output = controller.Update(input, caps);
            input.ToStop -= input.Speed * input.Dt;
            Assert.False(controller.Resting);
            Assert.Equal(0, output.LocoBrake);
            Assert.Equal(0, output.TrainBrake);
        }
        Assert.InRange(input.ToStop, 9, 10);
    }

    [Theory]
    [InlineData(false, false)] // Net zero despite repeated forward strokes.
    [InlineData(false, true)]  // Wheels turning at a stand.
    [InlineData(true, false)]  // A traction motor still needs its cooldown at a crawl.
    public void ASteamProgressResetDoesNotHideAStallOrDefeatMotorProtection(bool motor, bool spinning)
    {
        var controller = new SpeedController();
        var input = new StandingSteam { Chest = 5 }.Input(180_000, 0.018, dragging: false);
        input.ToStop = 11.2;
        input.MotorCurrentKnown = motor;
        input.Slipping = spinning;
        for (var i = 0; i < 220 && !controller.Resting; i++)
        {
            input.Speed = spinning ? 0 : motor || i % 20 < 10 ? 0.08 : -0.08;
            controller.Update(input, Freight);
        }
        Assert.True(controller.Resting);
        var held = controller.Update(input, Freight);
        Assert.Equal(0, held.Throttle);
        Assert.Equal(1, held.LocoBrake);
    }

    [Fact]
    public void StandingSpeedometerBiasDoesNotCountAsForwardProgress()
    {
        var controller = new SpeedController();
        var input = new StandingSteam { Chest = 5 }.Input(180_000, 0.018, dragging: false);
        input.Speed = 0.036;
        for (var i = 0; i < 220 && !controller.Resting; i++)
            controller.Update(input, Freight);
        Assert.True(controller.Resting);
    }

    [Fact]
    public void ADieselTakesUpPowerAsBefore()
    {
        var controller = new SpeedController();
        var input = new ControlInput { Speed = 0, Target = 5, ToStop = 500, Dt = 0.2, BrakesDragging = true, Uphill = 0.01, TrainMass = 3_000_000, GripForce = 100_000 };
        ControlOutput output = default;
        for (var i = 0; i < 100 && (i == 0 || controller.TakingUpPower); i++)
            output = controller.Update(input, Freight);
        Assert.Equal(CantMove.No, controller.CantMove);
        Assert.Equal(0.35, output.Throttle, 2);
        Assert.Equal(0, output.CutoffTrim);
    }

    [Fact]
    public void TheCutoffShortensOnlyOnASlipAndComesBack()
    {
        var controller = new SpeedController();
        var input = new ControlInput { Speed = 2, Target = 5, ToStop = 500, Dt = 0.2, ChestKnown = true, ChestPressure = 14, FeedPressure = 14.4, GripShare = 0.97 };
        Assert.Equal(0, controller.Update(input, Freight).CutoffTrim);
        input.Slipping = true;
        Assert.Equal(0.35, controller.Update(input, Freight).CutoffTrim, 3);
        input.Slipping = false;
        for (var t = 0.0; t < 3.8; t += 0.2)
            Assert.Equal(0.35, controller.Update(input, Freight).CutoffTrim, 3);
        ControlOutput output = default;
        for (var t = 0.0; t < 5; t += 0.2)
            output = controller.Update(input, Freight);
        Assert.Equal(0, output.CutoffTrim);
    }

    [Fact]
    public void TheTrimShortensTheWorkingCutoffButNeverTheShutCorner()
    {
        Assert.Equal(1.0, SteamGear.Reverser(locoForwardSpeed: 1.0, throttle: 0.5, orderedForward: true, currentReverser: 1.0)!.Value, 3);
        Assert.Equal(0.825, SteamGear.Reverser(locoForwardSpeed: 1.0, throttle: 0.5, orderedForward: true, currentReverser: 1.0, trim: 0.35)!.Value, 3);
        Assert.Equal(0.8, SteamGear.Reverser(locoForwardSpeed: 1.0, throttle: 0.5, orderedForward: true, currentReverser: 1.0, trim: 0.9)!.Value, 3);
        Assert.Equal(0.175, SteamGear.Reverser(locoForwardSpeed: -1.0, throttle: 0.5, orderedForward: false, currentReverser: 0.0, trim: 0.35)!.Value, 3);
        // Shut and drifting it drops into the corner whatever the trim.
        Assert.Equal(1.0, SteamGear.Reverser(locoForwardSpeed: 12.0, throttle: 0.0, orderedForward: true, currentReverser: 0.6, trim: 0.35)!.Value, 3);
    }

    [Fact]
    public void ItLearnsThePullPerBarOnlyStandingAndNotSlipping()
    {
        var chest = new SteamChest();
        chest.Observe(6, 14.4, 0.5, 150_000, standing: false, slipping: false, dt: 0.2);
        Assert.True(double.IsNaN(chest.ForcePerBar));
        chest.Observe(6, 14.4, 0.5, 150_000, standing: true, slipping: true, dt: 0.2);
        Assert.True(double.IsNaN(chest.ForcePerBar));
        chest.Observe(6, 14.4, 0.5, 150_000, standing: true, slipping: false, dt: 0.2);
        Assert.Equal(15_000, chest.ForcePerBar, 0);
        Assert.Equal(13.4, chest.ChestFor(1e9), 3);
        chest.Observe(double.NaN, 14.4, 0.5, 150_000, standing: true, slipping: false, dt: 0.2);
        Assert.False(chest.Known);
        Assert.True(double.IsNaN(chest.ChestFor(10_000)));
    }
}
