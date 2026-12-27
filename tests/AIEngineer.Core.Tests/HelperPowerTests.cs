using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class HelperPowerTests
{
    private static HelperInput BaseInput(bool helperIsSteam, bool leadIsSteam) => new()
    {
        Dt = 0.2,
        Working = true,
        WantAhead = true,
        SameWay = true,
        Standing = true,
        LocoForwardSpeed = 0,
        HelperIsSteam = helperIsSteam,
        LeadIsSteam = leadIsSteam,
        LeadThrottle = 0.6,
        LeadReverser = 1.0,
        LeadDynamicBrake = 0,
        CurrentReverser = 1.0,
        EngineRunning = true,
    };

    [Fact]
    public void SteamBehindSteamMatchesRegulatorAndCutoffAndDriftsInFullGear()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: true, leadIsSteam: true);

        // Standing: full cutoff even if lead is hooked up, immediate regulator follow.
        inp.LeadReverser = 0.70; // 40 % forward cutoff
        inp.LeadThrottle = 0.55;
        var out1 = h.Tick(inp);
        Assert.Equal(0.55, out1.Throttle, 3);
        Assert.Equal(1.0, out1.SteamReverser!.Value, 3);
        Assert.Equal(0, out1.LocoBrake);

        // Moving with lead hooked up to 35 % cutoff -> matches 35 % (above 25 % floor).
        inp.Standing = false;
        inp.LocoForwardSpeed = 8.0;
        inp.LeadReverser = 0.675; // 35 % forward cutoff
        var out2 = h.Tick(inp);
        Assert.Equal(0.55, out2.Throttle, 3);
        Assert.Equal(0.675, out2.SteamReverser!.Value, 3);

        // Moving with lead hooked up below 25 % -> floored at 25 %.
        inp.LeadReverser = 0.575; // 15 % forward cutoff
        var out3 = h.Tick(inp);
        Assert.Equal(0.625, out3.SteamReverser!.Value, 3);

        // Facing opposite way -> helper reverser is mirrored to reverse.
        inp.SameWay = false;
        var outOpp = h.Tick(inp);
        Assert.False(outOpp.Forward);
        Assert.Equal(0.375, outOpp.SteamReverser!.Value, 3);

        // Shut off while rolling -> drops to full gear in direction of motion so cylinders don't drift hooked up.
        inp.SameWay = true;
        inp.LeadThrottle = 0.0;
        var outCoast = h.Tick(inp);
        Assert.Equal(0, outCoast.Throttle);
        Assert.Equal(1.0, outCoast.SteamReverser!.Value, 3);

        // Lead reverser opposing -> shut off.
        inp.LeadThrottle = 0.7;
        inp.LeadReverser = 0.2;
        var outRev = h.Tick(inp);
        Assert.Equal(0, outRev.Throttle);
        Assert.Equal(HelperLimit.LeadOpposing, outRev.Limit);
    }

    [Fact]
    public void SteamHelperBehindDieselLeadChoosesCutoffFromSpeed()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: true, leadIsSteam: false);
        inp.LeadReverser = 1.0; // discrete diesel forward (100 % travel)
        inp.LeadThrottle = 0.5;

        // Standing / start -> full gear.
        var start = h.Tick(inp);
        Assert.Equal(0.5, start.Throttle, 3);
        Assert.Equal(1.0, start.SteamReverser!.Value, 3);

        // Road speed (15 m/s) with moderate throttle -> SteamGear hooks up well below 100 % (unlike copying diesel's 1.0).
        inp.Standing = false;
        inp.LocoForwardSpeed = 15.0;
        var cruise = h.Tick(inp);
        Assert.Equal(0.5, cruise.Throttle, 3);
        Assert.InRange(cruise.SteamReverser!.Value, 0.58, 0.65);

        // Heavy pull (> 65 % throttle at 15 m/s) -> SteamGear lengthens cutoff compared to moderate throttle.
        inp.LeadThrottle = 0.95;
        var heavy = h.Tick(inp);
        Assert.True(heavy.SteamReverser!.Value > cruise.SteamReverser.Value + 0.08,
            $"expected longer cutoff on heavy pull ({heavy.SteamReverser:F3} vs {cruise.SteamReverser:F3})");

        // Diesel lead in neutral -> steam helper shuts off and drops to full gear while moving.
        inp.LeadReverser = 0.5;
        var neutral = h.Tick(inp);
        Assert.Equal(0, neutral.Throttle);
        Assert.Equal(HelperLimit.LeadNeutral, neutral.Limit);
        Assert.Equal(1.0, neutral.SteamReverser!.Value, 3);
    }

    [Fact]
    public void DieselHelperBehindSteamLeadFollowsPlainRegulatorAndRampsSmoothly()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: false, leadIsSteam: true);
        inp.Standing = false;
        inp.LocoForwardSpeed = 10.0;
        inp.LeadThrottle = 0.9;
        inp.LeadReverser = 0.65; // Steam lead hooked up to 30 % forward cutoff at cruising speed

        // Opens smoothly at DieselThrottleRate (0.15/s), not slamming straight to 0.9.
        var o1 = h.Tick(inp);
        Assert.Equal(0.03, o1.Throttle, 4); // 0.15 * 0.2 s
        Assert.Null(o1.SteamReverser);
        Assert.True(o1.Forward);

        // After 7 s of steady 90 % regulator at 30 % steam cutoff, diesel reaches full 90 % (not 0.9 * 0.3 = 0.27).
        HelperOutput last = o1;
        for (var i = 0; i < 35; i++)
            last = h.Tick(inp);
        Assert.Equal(0.9, last.Throttle, 3);

        // Closing regulator shuts diesel off immediately (no lag).
        inp.LeadThrottle = 0;
        var shut = h.Tick(inp);
        Assert.Equal(0, shut.Throttle);

        // Steam lead in mid-gear -> diesel shuts off.
        inp.LeadThrottle = 0.5;
        inp.LeadReverser = 0.5;
        var mid = h.Tick(inp);
        Assert.Equal(0, mid.Throttle);
        Assert.Equal(HelperLimit.LeadNeutral, mid.Limit);
    }

    [Fact]
    public void DieselHelperHoldsThrottleZeroUntilReverserMatches()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: false, leadIsSteam: false);
        inp.WantAhead = false;
        inp.SameWay = true;
        inp.LeadReverser = 0.0;
        inp.CurrentReverser = 1.0; // still in forward while waiting to throw reverse

        var blocked = h.Tick(inp);
        Assert.False(blocked.Forward);
        Assert.Equal(0, blocked.Throttle);

        // Once reverser has moved to reverse (0.0), throttle opens cleanly.
        inp.CurrentReverser = 0.0;
        var moving = h.Tick(inp);
        Assert.True(moving.Throttle > 0);
    }

    [Fact]
    public void LeadDynamicBrakeShutsHelperOff()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: false, leadIsSteam: false);
        for (var i = 0; i < 20; i++)
            h.Tick(inp);

        inp.LeadDynamicBrake = 0.4;
        var outBrake = h.Tick(inp);
        Assert.Equal(0, outBrake.Throttle);
        Assert.Equal(0, outBrake.LocoBrake);
        Assert.Equal(HelperLimit.LeadBraking, outBrake.Limit);
    }

    [Fact]
    public void HelperProtectsMotorsAmpsFusesGearboxAndTopSpeed()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: false, leadIsSteam: true);
        inp.LeadThrottle = 1.0;

        // Ramp up to full power first.
        HelperOutput o = default;
        for (var i = 0; i < 40; i++)
            o = h.Tick(inp);
        Assert.Equal(1.0, o.Throttle, 3);

        // Hot motors / hydraulic oil at 115 °C -> eased to 0.15 floor.
        inp.MotorHeat = 115;
        o = h.Tick(inp);
        Assert.Equal(0.15, o.Throttle, 3);
        Assert.Equal(HelperLimit.HotMotors, o.Limit);
        inp.MotorHeat = 80;

        // Generator amps > 80 % holds throttle; > 92 % cuts throttle.
        inp.AmpsShare = 0.85;
        var held = h.Tick(inp);
        Assert.Equal(0.15, held.Throttle, 3);
        Assert.Equal(HelperLimit.AmpsLimit, held.Limit);

        inp.AmpsShare = 0.96;
        var cut = h.Tick(inp);
        Assert.True(cut.Throttle < held.Throttle);
        Assert.Equal(HelperLimit.AmpsLimit, cut.Limit);
        inp.AmpsShare = 0;

        // Fuse off -> immediate zero.
        inp.FuseOff = true;
        o = h.Tick(inp);
        Assert.Equal(0, o.Throttle);
        Assert.Equal(HelperLimit.FuseOff, o.Limit);
        inp.FuseOff = false;

        // Engine off -> immediate zero.
        inp.EngineRunning = false;
        o = h.Tick(inp);
        Assert.Equal(0, o.Throttle);
        Assert.Equal(HelperLimit.EngineOff, o.Limit);
        inp.EngineRunning = true;

        // Gearbox faulted -> immediate zero.
        inp.GearboxFaulted = true;
        o = h.Tick(inp);
        Assert.Equal(0, o.Throttle);
        Assert.Equal(HelperLimit.GearboxFault, o.Limit);
        inp.GearboxFaulted = false;

        // Gearbox power-cut (shifting) holds modest demand without winding up throttle.
        inp.PowerCut = true;
        o = h.Tick(inp);
        Assert.Equal(0.1, o.Throttle, 3);
        var oAgain = h.Tick(inp);
        Assert.Equal(0.1, oAgain.Throttle, 3);
        inp.PowerCut = false;

        // Top drivetrain speed (e.g. DM3 towed above top gear redline) -> shuts off.
        inp.DrivetrainMaxSpeed = 14.0;
        inp.LocoForwardSpeed = 14.5;
        o = h.Tick(inp);
        Assert.Equal(0, o.Throttle);
        Assert.Equal(HelperLimit.TopSpeed, o.Limit);
    }

    [Fact]
    public void HelperProtectsOwnWheelslipAndProactivelySands()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: false, leadIsSteam: true);
        inp.LeadThrottle = 0.8;
        inp.Standing = false;
        inp.LocoForwardSpeed = 3.0;

        for (var i = 0; i < 30; i++)
            h.Tick(inp);

        // Routine heavy dry pull (0.78) does not waste sand; near the dry adhesion limit (0.95) fires a burst before slip.
        inp.RailAdhesion = 1.0;
        inp.UnsandedGripShare = 0.78;
        inp.GripShare = 0.78;
        Assert.False(h.Tick(inp).Sand);
        inp.UnsandedGripShare = 0.95;
        inp.GripShare = 0.95;
        var sandy = h.Tick(inp);
        Assert.Equal(0.5f, sandy.SandAmount);

        // Active wheelslip cuts throttle immediately, holds sand on, and sets a recovery ceiling.
        inp.Slipping = true;
        inp.SlipLevel = 0.5;
        var slip1 = h.Tick(inp);
        Assert.True(slip1.Throttle < sandy.Throttle - 0.1);
        Assert.Equal(1f, slip1.SandAmount);
        Assert.Equal(HelperLimit.WheelSlip, slip1.Limit);

        // After slip stops, throttle stays capped during hold window instead of jumping back to 0.8.
        inp.Slipping = false;
        inp.SlipLevel = 0;
        inp.UnsandedGripShare = 0.4;
        inp.GripShare = 0.4;
        var after = h.Tick(inp);
        Assert.Equal(slip1.Throttle, after.Throttle, 3);
        Assert.Equal(1f, after.SandAmount); // post-slip sand still running
    }

    [Fact]
    public void StoppedHelperAppliesIndependentBrakeAndDropsSteamToCorner()
    {
        var h = new HelperController();
        var inp = BaseInput(helperIsSteam: true, leadIsSteam: true);
        inp.Working = false;

        // Standing -> full independent brake.
        inp.Standing = true;
        var stand = h.Tick(inp);
        Assert.Equal(0, stand.Throttle);
        Assert.Equal(1.0, stand.LocoBrake);
        Assert.Null(stand.Forward);
        Assert.Null(stand.SteamReverser);

        // Rolling -> half independent brake, steam reverser dropped to full gear in motion direction.
        inp.Standing = false;
        inp.LocoForwardSpeed = -5.0;
        var roll = h.Tick(inp);
        Assert.Equal(0, roll.Throttle);
        Assert.Equal(0.5, roll.LocoBrake);
        Assert.Equal(0.0, roll.SteamReverser!.Value, 3);
    }
}
