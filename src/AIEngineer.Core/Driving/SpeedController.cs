using System;

namespace AIEngineer.Core.Driving
{
    // Lead and helper share the same response, with independent history for each locomotive.
    internal struct SlipControl
    {
        internal double Ceiling, Hold, SandFor, LastLevel, Until, SandUntil;
        internal bool WasSlipping;

        internal static SlipControl Initial => new SlipControl
        {
            Ceiling = 1,
            Until = double.NegativeInfinity,
            SandUntil = double.NegativeInfinity
        };

        internal double Cut(ControlTuning t, double throttle, double throttleWas, double level,
            double grip, double clock, double dt)
        {
            // Once wheelslip is decaying quickly and pull is under the rail limit, the
            // wheels are already catching (just smoothing down): hold the cut throttle
            // rather than chopping all the way to idle.
            var catching = WasSlipping && level > 0 && LastLevel > 0
                && level < LastLevel * 0.85 && grip < 1;
            if (catching)
                throttle = Math.Min(throttle, throttleWas);
            else
            {
                var cut = t.SlipCut * dt + (WasSlipping ? 0 : t.SlipInitialCut);
                throttle = Math.Max(0, Math.Min(throttle, throttleWas) - cut);
            }
            Ceiling = throttle;
            if (!WasSlipping)
            {
                Hold = clock - Until < t.SlipRepeatWithin
                    ? Math.Min(t.SlipHoldMost, Math.Max(t.SlipHold, Hold * 2))
                    : t.SlipHold;
                SandFor = clock - SandUntil < t.SandRepeatWithin
                    ? Math.Min(t.SandMost, Math.Max(t.SandFor, SandFor * 2))
                    : t.SandFor;
            }
            // If it had to close all the way to idle to catch, don't hold idle long on a grade.
            var hold = Ceiling < 0.05 ? Math.Min(Hold, 2.0) : Hold;
            Until = clock + hold;
            SandUntil = clock + SandFor;
            return throttle;
        }
    }

    /// <summary>The controls an engineer works, each 0 to 1.</summary>
    public struct ControlOutput
    {
        public double Throttle;
        public double TrainBrake;
        public double LocoBrake;
        public double DynamicBrake;

        /// <summary>Fraction of full flow on a variable sander. A protective request always restores full flow.</summary>
        public float SandAmount;
        public bool Sand { get => SandAmount > 0; set => SandAmount = value ? 1f : 0f; }

        /// <summary>Finish a grade stop with the measured brake force through the stock low-speed taper.</summary>
        public bool FinishGradeStop;

        /// <summary>
        /// Signed impulse lost to the stock low-speed brake taper, in N·s.
        /// Count at most one normal driving tick and never reverse the axle.
        /// </summary>
        public float GradeStopImpulse(float speed, float mass, float brakeForce, float dt)
        {
            var v = Math.Abs(speed);
            if (!FinishGradeStop || !(v > 0.001f && v < 0.1f && mass > 0 && brakeForce > 0 && dt > 0))
                return 0;
            var missing = brakeForce * (1f - v / 0.1f) * Math.Min(dt, 0.2f);
            return -Math.Sign(speed) * Math.Min(mass * v, missing);
        }

        /// <summary>
        /// Under Realistic Brakes, whether to bail off the engine's automatic
        /// brake application while the train's brakes stay applied (moving on a
        /// normal service reduction or freeing sliding S-6 drivers during a moving
        /// stop, never at a stand).
        /// </summary>
        public bool BailOff;

        /// <summary>Whether hot traction motors (or a hot drivetrain) held the power back this tick: for the status (#249).</summary>
        public bool HotMotors;
        /// <summary>
        /// A steam loco's cutoff held short of full gear after a slip: its working
        /// reverser travel is kept under 1 minus this (0 for none; see
        /// <see cref="SteamGear.Reverser"/>). Shutting the regulator takes pull off a
        /// steam engine slowly, the chest driving on what it holds; a shorter cutoff
        /// takes some off on the next stroke (#251).
        /// </summary>
        public double CutoffTrim;

        public override string ToString() =>
            $"throttle {Throttle:F2} train {TrainBrake:F2} loco {LocoBrake:F2} dynamic {DynamicBrake:F2}";
    }

    /// <summary>What the controller knows each tick.</summary>
    public struct ControlInput
    {
        /// <summary>Speed toward the leading end, m/s; negative when rolling back.</summary>
        public double Speed;

        /// <summary>The planner's target now, m/s.</summary>
        public double Target;

        /// <summary>Meters to where the train must be stopped; infinity if nowhere ahead.</summary>
        public double ToStop;

        /// <summary>Hold the train stopped where it stands.</summary>
        public bool Hold;

        /// <summary>Ordered to stand (a speed of nothing): no creep toward a stop, a hold once stopped.</summary>
        public bool Halt;

        /// <summary>Seconds since the last tick.</summary>
        public double Dt;

        /// <summary>
        /// Brakes still on behind the loco (a car's cylinders not yet
        /// released, a hand brake, the train line not charged): standing,
        /// the controller takes no power until they're off.
        /// </summary>
        public bool BrakesDragging;
        /// <summary>Cars still braking, distinct from a low pipe or charging reservoirs.</summary>
        public bool CarBrakesApplied;

        /// <summary>
        /// The planner's target a brake delay ahead of the train, if
        /// <see cref="HasTargetAhead"/>: under slow air the brake goes on
        /// once that falls below the speed, so it bites as the target
        /// itself starts down.
        /// </summary>
        public double TargetAhead;
        public bool HasTargetAhead;

        /// <summary>
        /// Close work (the run in to a coupling): the target is kept to
        /// within a quarter of a meter a second, not the looser band that
        /// keeps a train on the road from see-sawing.
        /// </summary>
        public bool Tight;

        /// <summary>Whether a loco's driven wheels are spinning on the rail.</summary>
        public bool Slipping;

        /// <summary>Worst loco wheelslip severity (0..1); 0 when unknown or not slipping.</summary>
        public double SlipLevel;

        /// <summary>Traction motor temperature, °C; 0 for a loco without traction motors.</summary>
        public double MotorHeat;

        /// <summary>The grade the train stands on, rise over run the way it is to go: positive uphill.</summary>
        public double Uphill;

        /// <summary>A direct-release train approaching a steep downhill stop.</summary>
        public bool SteepStop;

        /// <summary>Loaded car cylinders with enough reservoir pressure for another service set.</summary>
        public bool CanResetMixedAir;

        /// <summary>Direct-release freight cylinders still empty after a reduction.</summary>
        public bool EmptyAmericanCylinders;

        /// <summary>The traction generator's current as a share of its limit; 0 when unknown.</summary>
        public double AmpsShare;

        /// <summary>
        /// Whether <see cref="AmpsShare"/> is read from traction motors, so their heat
        /// is eased through the current (<see cref="ControlTuning.MotorAmpsFloor"/>);
        /// without, <see cref="MotorHeat"/> is a mapped drivetrain temperature and caps the throttle.
        /// </summary>
        public bool MotorCurrentKnown;

        /// <summary>The most grip-limited loco's driving force as a share of what the rail will take before its wheels slip; 0 when unknown.</summary>
        public double GripShare;

        /// <summary>Whether <see cref="ChestPressure"/> and <see cref="FeedPressure"/> are read: a steam loco's.</summary>
        public bool ChestKnown;

        /// <summary>A steam loco's steam chest pressure, absolute bar, as the game gives it.</summary>
        public double ChestPressure;

        /// <summary>The pressure its chest fills from (the boiler's), absolute bar.</summary>
        public double FeedPressure;

        /// <summary>The train's mass, kg; 0 when unknown.</summary>
        public double TrainMass;

        /// <summary>The driven locos' rail grip limit now, unsanded, N: the pull at which their wheels slip; 0 when unknown.</summary>
        public double GripForce;


        /// <summary>Optional cap on the final-stop deceleration counted on, m/s² (0 uses the tuning default); used when braking a short cut on the independent alone.</summary>
        public double FinalDeceleration;
        /// <summary>
        /// The same driving force as a share of what the rail would take without
        /// sand (0 when unknown, in which case <see cref="GripShare"/> stands in):
        /// lets the sander turn on before the rail is exceeded and stay on without
        /// chattering once sand raises adhesion.
        /// </summary>
        public double UnsandedGripShare;

        /// <summary>Whether traction power is currently suppressed by a manual gearbox shift or neutral engagement.</summary>
        public bool PowerCut;

        /// <summary>Share of the train's mass braked by the engine's independent (loco, tender, MU partners); 0 when unknown.</summary>
        public double LocoMassShare;

        /// <summary>Engine brake cylinder pressure as a share of full independent (0..1); negative when unknown.</summary>
        public double LocoBrakeCylinderShare;

        /// <summary>Total cars in the consist (0 when unknown); used to scale slow-air propagation wait.</summary>
        public int CarCount;

        /// <summary>Whether any car in the train currently has a hand brake set: the controller never takes power with hand brakes on.</summary>
        public bool HandbrakesOn;
        /// <summary>Build enough measured pull to hold the grade before releasing the car hand brakes.</summary>
        public bool ProvePull;

        /// <summary>Whether the engineer is setting hand brakes on a grade before releasing the train brake to charge.</summary>
        public bool HoldForHandbrakes;

        /// <summary>Whether the brake pipe is too empty to brake (&lt; 1.5 bar) and all available hand brakes are already set: don't vent the pipe trying to reapply.</summary>
        public bool PipeEmptyForBrake;

        /// <summary>
        /// Effective rail adhesion factor relative to dry rail, 0.2 to 1.0 (0 treated as 1.0 dry).
        /// Combines weather wetness (stock rain or Dynamic Seasons winter) and any per-car ECS
        /// friction reduction (snowdrifts, autumn rail leaves).
        /// </summary>
        public double RailAdhesion;

        /// <summary>Whether any car or loco in the consist is currently in wheel slide while braking.</summary>
        public bool WheelSliding;

        /// <summary>Worst wheel slide severity across the consist (0..1); 0 when not sliding.</summary>
        public double WheelSlideLevel;

        /// <summary>Whether a locomotive in the consist is currently in wheel slide.</summary>
        public bool LocoWheelSliding;

        /// <summary>Sandbox fill share (0..1) across the powered locos; null when unknown.</summary>
        public double? SandLevel;
    }

    /// <summary>The train's controls as the engineer finds them.</summary>
    public struct ControlCapabilities
    {
        /// <summary>Whether cars behind the loco brake on the train brake (false for a light engine with an independent brake).</summary>
        public bool HasTrainBrake;

        /// <summary>
        /// For a light engine (<see cref="HasTrainBrake"/> false) that physically has a train brake handle:
        /// allows automatic brake strictly as a last-resort safety backup if independent is truly full and still failing to stop.
        /// </summary>
        public bool HasBackupTrainBrake;

        public bool HasDynamicBrake;

        /// <summary>
        /// The train brake is Realistic Brakes': an application runs down
        /// the train over many seconds, and (American equipment) any rise in
        /// the pipe releases the cars all the way and they take minutes to
        /// recharge. So it is set and held, stepped up if need be, never
        /// eased while moving; the loco and dynamic brakes do the fine work.
        /// </summary>
        public bool SlowAir;

        /// <summary>European equipment throughout, with graduated release.</summary>
        public bool GraduatedRelease;

        /// <summary>All freight cars use European distributors, even behind an American engine.</summary>
        public bool EuropeanCars;

        /// <summary>
        /// Short cut under slow air: work the loco's independent brake alone while it holds
        /// the braking curve, and bring in the train brake automatically if the independent
        /// brake saturates and the train still falls behind the curve before a stop.
        /// </summary>
        public bool PreferIndependent;

        /// <summary>
        /// The loco's independent brake is manual-lap (Realistic Brakes' American
        /// E-T S-6: running, lap, slow application, quick application), so it
        /// builds pressure more slowly than a self-lapping independent.
        /// </summary>
        public bool ManualLapLocoBrake;

        /// <summary>Whether the throttle/regulator is continuous (steam) rather than notched, so next-notch jump projection does not apply.</summary>
        public bool ContinuousThrottle;
    }

    /// <summary>
    /// Maps a desired independent brake share (0 to 1) onto Realistic Brakes'
    /// S-6 manual-lap independent positions (0.25 running, 0.50 lap, 0.75 slow
    /// application) from the engine's current brake cylinder gauge pressure.
    /// </summary>
    public static class ManualLapIndependent
    {
        public const double Running = 0.25;
        public const double Lap = 0.50;
        public const double SlowApplication = 0.75;
        public const double MaxBar = 3.1;

        public static double Handle(double level, double cylinderBar, double maxBar = MaxBar)
        {
            if (level <= 0.01)
                return Running;
            if (level >= 0.98)
                return cylinderBar < maxBar - 0.15 ? SlowApplication : Lap;
            var target = Math.Max(0, Math.Min(1, level)) * maxBar;
            if (cylinderBar < target - 0.12)
                return SlowApplication;
            if (cylinderBar > target + 0.15)
                return Running;
            return Lap;
        }
    }

    public sealed class ControlTuning
    {
        internal double HeatCap(double heat, bool currentKnown)
        {
            var onset = currentKnown ? MotorBackstopFrom : MotorEaseFrom;
            var span = currentKnown ? Math.Max(1e-6, MotorBackstopTo - MotorBackstopFrom) : MotorEaseSpan;
            return heat > onset ? Math.Max(MotorEaseFloor, 1 - (heat - onset) / span) : 1;
        }

        internal double EaseGrip(double previous, double requested, double grip, double target, double dt) =>
            Math.Max(previous * target / grip, Math.Min(requested, previous) - GripCut * dt);

        /// <summary>Throttle per m/s of shortfall.</summary>
        public double ThrottleGain = 0.15;

        /// <summary>Throttle added per second per m/s of steady shortfall.</summary>
        public double ThrottleIntegral = 0.03;

        /// <summary>Seconds ahead the controller looks at the current acceleration.</summary>
        public double AccelerationLead = 2.5;

        /// <summary>Within this shortfall, m/s, the throttle's integral builds; and no further than this.</summary>
        public double IntegralBand = 1.5;
        public double IntegralLimit = 0.7;

        /// <summary>
        /// The fastest the throttle opens, per second: about a notch every 1.4 s
        /// (a crew notches up, it doesn't slam). At twice this a DE2 under
        /// 300 t blew its motors' fuse on a grade (in game, 2026-11-18).
        /// </summary>
        public double ThrottleRate = 0.06;

        /// <summary>
        /// Well under its target (past <see cref="IntegralBand"/>, or standing
        /// short of where it's going) and gaining
        /// less than <see cref="StallAcceleration"/>, m/s², the throttle keeps
        /// opening by this much a second, up to full: a heavy train, or one
        /// on a grade, that the proportional part alone can't start or keep
        /// going (a DE2 sat at a third throttle under two loaded hoppers for
        /// 47 minutes in game, 2026-11-05).
        /// </summary>
        public double StallRamp = 0.05;
        public double StallAcceleration = 0.03;

        /// <summary>
        /// At this throttle or more with the train not moving for
        /// <see cref="StallLimit"/> s, the throttle comes off for
        /// <see cref="StallRest"/> s: a traction motor at full current and no
        /// speed overheats, and in Derail Valley an overheated motor dies or
        /// blows its fuse.
        /// </summary>
        public double StallThrottle = 0.6;
        public double StallLimit = 20;
        public double StallRest = 60;

        /// <summary>
        /// With the wheels slipping the throttle drops by
        /// <see cref="SlipInitialCut"/> at once and <see cref="SlipCut"/> a
        /// second until they bite, stays at or under where they did for
        /// <see cref="SlipHold"/> s (doubling up to <see cref="SlipHoldMost"/>
        /// when another slip comes within <see cref="SlipRepeatWithin"/> s of
        /// the last hold ending, so the engineer stops slamming back into a
        /// notch the rail won't take), then rises only by
        /// <see cref="SlipRecovery"/> a second. The sand runs for
        /// <see cref="SandFor"/> s after a slip; a slip within
        /// <see cref="SandRepeatWithin"/> s of the sand ending doubles that,
        /// up to <see cref="SandMost"/>.
        /// </summary>
        public double SlipInitialCut = 0.08;
        public double SlipCut = 0.6;
        public double SlipHold = 4;
        public double SlipHoldMost = 16;
        public double SlipRepeatWithin = 15;
        public double SlipRecovery = 0.025;
        public double SandFor = 2;
        public double SandRepeatWithin = 6;
        public double SandMost = 8;

        /// <summary>
        /// Non-latching burst sanding on the unsanded grip share: instead of
        /// holding sand on indefinitely on poor rail, fires a short burst
        /// (<see cref="SandBurst"/> s) with a cooldown floor (<see cref="SandCooldown"/> s)
        /// and eases throttle back toward <see cref="SandEaseHold"/> when moving so
        /// the wheels hold unsanded. Continuous sand engages only when the train
        /// genuinely stalls against rail grip (<see cref="ContinuousSandWait"/> s
        /// moving, <see cref="StandStallSandWait"/> s standing unbraked). Below
        /// <see cref="SandLowShare"/> of a box, sand is rationed to active slip/slide,
        /// stalled-train recovery, and urgent stops.
        /// </summary>
        public double SandGripOn = 0.94;
        public double SandPoorRailGripOn = 0.91;
        public double SandEaseHold = 0.86;
        public double SandEaseMost = 0.94;
        public double SandBurst = 2.0;
        public double SandCooldown = 6.0;
        public double SandLowShare = 1.0 / 3.0;
        public double PoorRailAdhesion = 0.80;
        public double ContinuousSandWait = 3.0;
        public double StandStallSandWait = 5.0;
        public double ContinuousSandTestEvery = 8.0;

        /// <summary>
        /// Traction motors over <see cref="MotorEaseFrom"/>, °C, get less
        /// throttle, falling to <see cref="MotorEaseFloor"/> over the next
        /// <see cref="MotorEaseSpan"/> degrees: the game blows their fuse after
        /// 5 s over 120 °C, and a heavy train at low speed gets there at full
        /// throttle in under half a minute (a DE2 under three loaded hoppers on
        /// a 1.56 % grade, in game, 2026-11-18).
        /// </summary>
        public double MotorEaseFrom = 100;
        public double MotorEaseSpan = 15;
        public double MotorEaseFloor = 0.15;

        public double MotorAmpsFloor = 0.45;

        /// <summary>Traction motors still get the throttle capped from this, °C, falling to <see cref="MotorEaseFloor"/> at <see cref="MotorBackstopTo"/>.</summary>
        public double MotorBackstopFrom = 112;
        public double MotorBackstopTo = 117;

        /// <summary>
        /// Over this share of the generator's current limit the throttle opens
        /// no further, and over <see cref="AmpsMost"/> it comes back: the game
        /// blows the generator's fuse the moment the limit is passed (a DE2
        /// powering against its brakes on a grade, in game, 2026-11-19).
        /// </summary>
        public double AmpsEaseFrom = 0.8;
        public double AmpsMost = 0.92;

        /// <summary>
        /// Over this share of the rail's grip the throttle opens no further,
        /// and over <see cref="GripMost"/> it comes back by
        /// <see cref="GripCut"/> a second and holds for <see cref="GripHold"/>
        /// s so a notched throttle doesn't bounce right back into the notch
        /// that exceeded grip: a crew feels for the rail rather than slipping
        /// and shutting off. On wet rail a DE2 starting 302 t put 150 kN
        /// against 84 kN of grip, slipped, shut off, and rolled back (in game,
        /// 2026-11-19).
        /// </summary>
        public double GripEaseFrom = 0.78;
        public double GripMost = 0.90;
        public double GripCut = 0.25;
        public double GripHold = 3;

        /// <summary>
        /// A steam start up a grade (#251) is tried only if the pull that holds the
        /// train there (its weight down the grade and <see cref="StartRolling"/>) is
        /// at most this share of the rail's grip, unsanded (the engineer doesn't sand
        /// standing on the brakes, and takes up at most <see cref="StartPullMost"/> of
        /// it); otherwise it keeps the brakes on and says the rail won't hold the
        /// train, rather than spin and roll back. In game an S282 and 574 t on wet
        /// 2.1 % needed 130 kN to stand where the rail held 97 kN (146 kN sanded):
        /// counting the sand, it let the brakes off and rolled back 5.5 m.
        /// </summary>
        public double StartGripMost = 0.80;
        /// <summary>How long the rail must read short of holding the train before the engineer says so, s.</summary>
        public double RailShortFor = 2;
        /// <summary>Rolling resistance counted on at a start, of the train's weight.</summary>
        public double StartRolling = 0.002;
        /// <summary>The pull a steam start takes up against the brakes: this much more than holds the train.</summary>
        public double StartPullOver = 1.3;
        /// <summary>... and at least this share of the rail's grip more.</summary>
        public double StartPullMargin = 0.05;
        /// <summary>... and never more than this share of the rail's grip unsanded, so the wheels hold as the brakes come off.</summary>
        public double StartPullMost = 0.85;
        /// <summary>The share of the chest aimed at that, reached, lets the brakes off.</summary>
        public double ChestReached = 0.9;
        /// <summary>How far ahead the chest's rise is projected against what it is to take up, s.</summary>
        public double ChestLead = 1.0;
        /// <summary>The working reverser travel given up on a steam loco's slip.</summary>
        public double CutoffTrimOnSlip = 0.35;
        /// <summary>How long the shortened cutoff holds after the last slip, s.</summary>
        public double CutoffTrimHold = 4;
        /// <summary>How fast the cutoff comes back after that, of the travel a second.</summary>
        public double CutoffTrimRecovery = 0.1;

        /// <summary>
        /// Size of one throttle step assumed when checking whether the next
        /// notch would exceed <see cref="GripNextMost"/> once moving and past
        /// notch 1: on a notched diesel (DE2 1/11, DE6/DH4 1/8) going from
        /// notch 2 to notch 3 adds half as much force again, so holding only
        /// at a fixed share still lets the next notch jump straight into wheel
        /// slip. Not applied at standstill or notch 1, where a diesel's base
        /// step isn't proportional to throttle (a DE2 at 50 % grip on notch 1
        /// would otherwise freeze at notch 1 and roll back on wet 1.6 %).
        /// </summary>
        public double GripStep = 0.09;
        public double GripNextMost = 0.98;

        /// <summary>Taking up power against the brakes stops at this share of the grip: past it the wheels would slip once the brakes are off.</summary>
        public double GripTakeUp = 0.75;

        /// <summary>
        /// Starting uphill from at least this grade with the train brake on,
        /// the engineer takes up power against the brakes first, then lets
        /// the train brake off while the loco brake and the power hold it,
        /// and lets the loco brake off once the cars are free. The other way
        /// round (brakes off, then power) a heavy train rolls back on the loco
        /// brake alone, and on wet rail never gets going (a DE2 under 302 t on
        /// 0.98 %, in game, 2026-11-18).
        /// </summary>
        public double GradeStartFrom = 0.004;

        /// <summary>The throttle taken up against the brakes: this, and <see cref="GradeStartPerGrade"/> per unit of grade, to at most <see cref="GradeStartMost"/>.</summary>
        public double GradeStartPower = 0.2;
        public double GradeStartPerGrade = 15;
        public double GradeStartMost = 0.6;

        /// <summary>On a grade start that needs sand (poor rail or heavy pull), brief post-release sand runs up to this speed, m/s, or for at most <see cref="GradeStartSandFor"/> s.</summary>
        public double GradeStartSandBelow = 1.0;
        public double GradeStartSandFor = 2.5;

        /// <summary>Under slow air, the most throttle worked against a set train brake: past it, the brake comes off rather than fight the power.</summary>
        public double AirStretchMax = 0.35;

        /// <summary>Overspeed, m/s, at which the engineer starts braking.</summary>
        public double BrakeOnOverspeed = 0.7;

        /// <summary>Overspeed, m/s, below which braking stops.</summary>
        public double BrakeOffOverspeed = 0.15;

        /// <summary>The same two for close work (<see cref="ControlInput.Tight"/>), and the overspeed at which slow air's train brake is set there.</summary>
        public double TightBrakeOnOverspeed = 0.25;
        public double TightBrakeOffOverspeed = 0.05;
        public double TightAirApplyOverspeed = 0.4;

        /// <summary>Brake per m/s of overspeed while braking.</summary>
        public double BrakeGain = 0.25;

        /// <summary>The brake held whenever braking, before the gain adds to it.</summary>
        public double BrakeBase = 0.15;

        /// <summary>The speed the train creeps at over the last meters to a stop, m/s.</summary>
        public double CreepSpeed = 1.0;

        /// <summary>Within this distance of the stop, at creep speed or less, the brakes go on hard, m.</summary>
        public double FinalStopDistance = 1.5;

        /// <summary>Seconds the final brake application takes to bite.</summary>
        public double FinalBrakeLead = 1.5;

        /// <summary>The deceleration counted on for the final stop, m/s².</summary>
        public double FinalDeceleration = 0.5;

        /// <summary>The train brake held while standing.</summary>
        public double HoldTrainBrake = 0.5;

        /// <summary>
        /// With cars behind the loco, the train brake does the slowing and
        /// stopping and the loco brake stays at or under this while the train
        /// moves (Ender Voidwalker, 2026-11-19: with ten cars behind, "the
        /// Engineer really wants to use the Independent at full tilt"); under
        /// <see cref="StandingBelow"/> m/s it goes full to hold the train.
        /// A light engine brakes on the loco brake as before.
        /// </summary>
        public double LocoBrakeWithCars = 0.2;
        public double StandingBelow = 0.1;

        /// <summary>Under slow air with cars behind, the train brake's first application at this overspeed, m/s, so it leads (alone, <see cref="AirApplyOverspeed"/>).</summary>
        public double AirApplyOverspeedWithCars = 0.5;

        /// <summary>On stock air with cars, the train brake for the last meters to the mark (the loco brake light): 0.7 with the loco brake full, before.</summary>
        public double FinalTrainBrakeWithCars = 0.85;

        /// <summary>On stock air with cars, this far over the target in the last meters, m/s, the loco brake goes full with the train brake.</summary>
        public double AllBrakeBehind = 2.0;

        /// <summary>Under slow air with cars, seconds between steps of the train brake in the last meters, when the train isn't slowing enough to stop at the mark.</summary>
        public double AirFinalStepWait = 3;

        /// <summary>
        /// A held train moving faster than this, m/s, gets the whole train
        /// brake, kept until it next takes power; and so does one held on a
        /// grade of <see cref="GradeStartFrom"/> or more, from the first. On
        /// wet rail on 1.08 %, 302 t held at 0.3 or 0.5 of the train brake
        /// slid (the game's wheel slide, a fifth of the grip) and crept back;
        /// at 0.7 or all of it, it stood (in game, 2026-11-19).
        /// </summary>
        public double HoldCreep = 0.05;

        /// <summary>
        /// Fallback low-speed uphill sanding when live grip telemetry is unavailable:
        /// only while moving under heavy throttle on a real grade.
        /// </summary>
        public double SandUphillFrom = 0.012;
        public double SandUphillBelow = 2.0;
        public double SandUphillThrottle = 0.65;

        /// <summary>
        /// Trying to move the train for <see cref="GiveUpAfter"/> s (wanting
        /// <see cref="GiveUpTarget"/> m/s or more, the stop at least
        /// <see cref="GiveUpStopClear"/> m off; waits for air, steam, a
        /// switch, or a stop not counted) and making less than
        /// <see cref="GiveUpRun"/> m of it, the engineer gives up: it can't
        /// start or keep the train moving here. A DE2 and 302 t on wet rail
        /// at 1.6 % under the train made 0 to 35 m in its first 180 s each
        /// time it failed, and 76 m or more each time it got away; once
        /// only 10 m in the first 120 s (in game, 2026-11-19).
        /// </summary>
        public double GiveUpAfter = 180;
        public double GiveUpRun = 30;
        public double GiveUpTarget = 0.3;
        public double GiveUpStopClear = 15;

        /// <summary>
        /// Rolled back this far, m, over its tries (net of the way made), it
        /// gives up at once: a start that got away never rolled back at all
        /// (2026-11-19), and a DE2 and 678 t on wet 1.8 % lost 46 m in the 180
        /// s it took to give up.
        /// </summary>
        public double GiveUpRollBack = 5;

        /// <summary>
        /// Under slow air a hold keeps only what is set, the loco brake
        /// doing the rest; but asked for with the train moving faster than
        /// <see cref="HoldSetAbove"/>, m/s, the train brake is set, and
        /// faster than <see cref="HoldFullAbove"/> it is full service: the
        /// loco brake alone won't stop a train, or hold one on a grade.
        /// </summary>
        public double HoldSetAbove = 1.0;
        public double HoldFullAbove = 3.0;

        /// <summary>
        /// Under slow air, seconds the loco brake may have the last meters
        /// to itself without slowing the train before the train brake goes
        /// on: a grade it can't hold.
        /// </summary>
        public double AirFinalPatience = 2.0;

        // ---- Slow air (Realistic Brakes) ----

        /// <summary>Overspeed, m/s, at which the train brake is set with the target steady (an overshoot the loco brake didn't catch).</summary>
        public double AirApplyOverspeed = 1.0;

        /// <summary>The first application: a little over the minimum reduction (about 0.5 bar).</summary>
        public double AirFirstSet = 0.35;

        /// <summary>What each step adds, and how long after the last before another, s (about the time an application takes to show in the speed).</summary>
        public double AirStep = 0.15;
        public double AirStepWait = 8;

        /// <summary>
        /// A step is made while the train is this far over its target, m/s,
        /// and slowing less than it must: as fast as the target falls, plus
        /// the overspeed closed over <see cref="AirCloseOver"/> seconds.
        /// </summary>
        public double AirStepOverspeed = 0.2;
        public double AirCloseOver = 20;

        /// <summary>This far over, m/s, and still gaining, steps come every <see cref="AirUrgentWait"/> s.</summary>
        public double AirUrgentOverspeed = 2.0;
        public double AirUrgentWait = 3;

        /// <summary>
        /// Downgrades steeper than <see cref="AirGradeFrom"/> under slow air close throttle and set
        /// the train brake <see cref="AirGradeLead"/> s before gravity would push speed past target,
        /// scaling the initial reduction by <see cref="AirGradeSetPerSlope"/> up to
        /// <see cref="AirGradeFirstMax"/> so slow air catches a steep descent near the limit.
        /// </summary>
        public double AirGradeFrom = 0.008;
        public double AirGradeLead = 6.0;
        public double AirGradeSetPerSlope = 18.0;
        public double AirGradeFirstMax = 0.70;

        /// <summary>
        /// Under slow air, within this of a stop, m, slower than
        /// <see cref="AirLetGoSpeed"/>, m/s, and under its target (the brake
        /// more than it needs), the train brake comes off and the loco brake
        /// takes the last meters: held on, it stalls the train short of the
        /// stop, which must then wait for the cars to release and creep on.
        /// Further out, within <see cref="AirLetGoFar"/> m, it comes off once
        /// the train is <see cref="AirLetGoUnder"/> m/s under its target at a
        /// yard pace: European brakes take most of a minute to release, so
        /// it must go early.
        /// </summary>
        public double AirLetGoDistance = 40;
        public double AirLetGoSpeed = 1.5;
        public double AirLetGoFar = 150;
        public double AirLetGoUnder = 1.0;

        /// <summary>Under slow air, the creep over the last meters, m/s, and the deceleration counted on for the final stop on the loco brake, m/s².</summary>
        public double AirCreepSpeed = 0.6;
        public double AirFinalDeceleration = 0.12;

        /// <summary>
        /// An application comes off once the train is this far under its
        /// target, m/s, with no stop within <see cref="AirReleaseClear"/> m
        /// plus <see cref="AirRechargeRun"/> seconds of running: the cars
        /// need about that long to recharge before they brake fully again.
        /// </summary>
        public double AirReleaseUnder = 1.0;
        public double AirReleaseClear = 250;
        public double AirRechargeRun = 60;

        /// <summary>The target falling faster than this, m/s per s, with the train over it at all, means the braking curve has begun: the brake goes on then rather than waiting for the overspeed.</summary>
        public double AirFalling = 0.04;

        /// <summary>
        /// Maximum <see cref="ControlInput.LocoMassShare"/> at which a train on
        /// slow air bails off the engine's automatic brake during a service
        /// reduction: above this (a short heavy cut that fell back to air), the
        /// engine's share of braking is needed to make the stop.
        /// </summary>
        public double BailMaxLocoMassShare = 0.35;

        /// <summary>Overspeed past the braking curve, m/s, above which service bail-off is suppressed even while decelerating (steep-grade accelerating overspeed suppresses earlier at 1.0 m/s).</summary>
        public double BailBehindCurve = 3.5;

        /// <summary>Seconds a self-lapping independent must be truly saturated before automatic backup engages.</summary>
        public double IndependentBackupWait = 3.0;

        /// <summary>Seconds a manual-lap S-6 independent must sit at full command (when cylinder pressure is unknown) before automatic backup engages.</summary>
        public double ManualLapBackupWait = 10.0;

        /// <summary>Speed, m/s, at which a departure wait reapplies full brakes (hysteresis clears below 0.05 m/s so static creep jitter doesn't vent the pipe).</summary>
        public double AirWaitRollReapplySpeed = 0.25;

        // ---- Icy / slippery rails & anti-slide braking ----

        /// <summary>Immediate brake ceiling drop on wheel-slide onset while braking.</summary>
        public double SlideInitialCut = 0.20;

        /// <summary>Additional brake ceiling drop per second while wheels remain locked in slide.</summary>
        public double SlideCut = 0.9;

        /// <summary>Lowest brake ceiling during active slide recovery so locked wheels unlock (game drops sliding grip to 20 %).</summary>
        public double SlideFloor = 0.08;

        /// <summary>Seconds to hold the reduced brake ceiling after wheel slide clears before ramping back up.</summary>
        public double SlideHold = 1.5;

        /// <summary>Rate per second at which the anti-slide brake ceiling recovers once grip returns.</summary>
        public double SlideRecovery = 0.12;

        /// <summary>
        /// On rail below dry, how fast (per second) the brake is let rise above the adhesion cap
        /// while it isn't slowing the train enough and no wheel slides: feeling for the rail,
        /// as a driver would, rather than holding a cap set for the worst train.
        /// </summary>
        public double BrakeProbeRate = 0.06;

        /// <summary>
        /// How far under the brake at which wheels began to slide the rest of that application
        /// stays (the brake it found the rail would take, less a margin).
        /// </summary>
        public double BrakeProbeBackoff = 0.10;

        /// <summary>
        /// Seconds after a slide ends before the brake may feel above where it slid again, and how fast
        /// (per second) it then may: one slide early in a long application (taking up the brake at
        /// 20 km/h) mustn't cap it for the whole of a snowy downgrade (it held 0.36 there and ran on, 2026-12-04).
        /// </summary>
        public double BrakeProbeRetryAfter = 5.0;
        public double BrakeProbeRetryRate = 0.02;

        /// <summary>
        /// Down a snowy grade with the train still gaining over its target, how far over the brake at which
        /// wheels began to slide it goes: a partly sliding wheel still brakes harder than one held just
        /// under its slide (the game blends a sliding wheel's force toward 40 % of its full force), and
        /// there nothing less holds a loaded train (Road 86 on snowdrift, 2026-12-04).
        /// </summary>
        public double SnowGradeSlideMargin = 0.15;

        /// <summary>Grade, falling, from which <see cref="SnowGradeSlideMargin"/> applies.</summary>
        public double SnowGradeFrom = 0.01;

        /// <summary>
        /// Stock air takes up 0.3 bar of a 1.5 bar reduction before braking.
        /// Above that deadband, allow 0.13 handle per percent of grade and
        /// trim by 0.15 per m/s of speed error.
        /// </summary>
        public double SnowGradeBrake = 13;
        public double SnowBrakeGain = 0.15;
        public double SnowSpeedBand = 0.15;
        public double SnowSandedIndependent = 0.71;

        /// <summary>
        /// On snow, the least wheel slide that counts as one: the game reports any slide over zero,
        /// and on snow the train brake gives flickers of a few thousandths that each cut the brake
        /// (it held 0.27 down Road 86 and ran to 68 km/h, 2026-12-04).
        /// </summary>
        public double SnowSlideFrom = 0.05;

        /// <summary>Below this rail adhesion factor, proactively sand during meaningful braking.</summary>
        public double BrakeSandAdhesion = 0.70;

        /// <summary>Seconds to keep sanding after a wheel slide clears on slippery rail (&lt; <see cref="BrakeSandAdhesion"/>).</summary>
        public double BrakeSandFor = 5;
    }

    /// <summary>
    /// Works throttle and brakes to follow the planner's target: a PI on
    /// the throttle, brakes from overspeed with hysteresis so it doesn't
    /// see-saw between power and brake, a creep over the last meters, and
    /// a hold once stopped.
    /// </summary>
    public sealed class SpeedController
    {
        private double throttle;
        private double integral;
        private bool braking;
        private double lastSpeed = double.NaN;
        private double acceleration;

        // The train brake application held under slow air, 0 for none, and when it was last made or stepped.
        private double airSet;
        private double airSetAt = double.NegativeInfinity;
        // Whether the current (or just-released) slow-air application came from a steep downgrade, so a
        // brief flat stretch near a stop doesn't dump full service at 11 km/h with drawn-down reservoirs.
        private bool downhillAirSet;
        // Once bail-off is suppressed for a steep downgrade or runaway during an active application,
        // keep the engine's brake in until that application releases or the cars clearly hold the grade
        // (so tires stay cool on a long held descent without dumping engine brake right before a stop).
        private bool bailLatchedOff;
        private double heldDescentFor;
        private double clock;
        // The overspeed last tick and how fast it changes, m/s per s, smoothed over about two seconds.
        private double lastOver = double.NaN;
        private double overRate;
        // The target last tick and how fast it changes, m/s per s, smoothed the same.
        private double lastTarget = double.NaN;
        private double targetRate;
        private bool curveWas;
        private double steadyFor;
        private double stalledFor;
        private double steamStallRun;
        private double downhillCoastFor;
        private double restUntil = double.NegativeInfinity;
        // How long the loco brake has had the last meters without slowing the train.
        private double notSlowingFor;
        // Under PreferIndependent, how long the loco brake has been saturated at full.
        private double independentSaturatedFor;
        // The throttle the wheels last bit at after slipping, until when it is kept to, and until when the sand runs.
        private SlipControl slip = SlipControl.Initial;
        private bool continuousSand;
        private bool testingUnsanded;
        private double continuousSandStartedAt = double.NegativeInfinity;
        private double continuousSandNextTest = double.NegativeInfinity;
        private double continuousSandEndedAt = double.NegativeInfinity;
        private double continuousSandTestWait;
        private double continuousSandTestSpeed;
        private double gripStallFor;
        private double sandBurstUntil = double.NegativeInfinity;
        private double sandCooldownUntil = double.NegativeInfinity;
        // Anti-slide braking ceiling (mirrors slip.Ceiling for throttle) and braking sand hold.
        private double slideCeiling = 1;
        // Feeling for the rail (BrakeProbeRate): how far over the adhesion cap the brake may now go,
        // the most it may reach since a slide began, and the train brake last put out.
        private double capProbe;
        private double probeTop = 1;
        private double lastTrainBrake;
        private double probeUsedAt = double.NegativeInfinity;
        // The lowest train brake at which a slide began this application (1: none yet).
        private double slideLevel = 1;
        private double slideUntil = double.NegativeInfinity;
        private double brakeSandUntil = double.NegativeInfinity;
        private bool wasSliding;
        private double lastSlideLevel;

        public SpeedController(ControlTuning tuning = null)
        {
            Tuning = tuning ?? new ControlTuning();
        }

        public ControlTuning Tuning { get; }

        public bool Braking => braking;

        /// <summary>The train brake held under slow air (0 for none): it stays across a <see cref="Reset"/>, as the handle does.</summary>
        public double AirSet => airSet;

        /// <summary>
        /// Under slow air, the application last needed just to hold a steady
        /// speed (0 on the level): the share of the brake a grade takes, which
        /// a stop can't count on.
        /// </summary>
        public double AirHolding { get; private set; }

        /// <summary>Whether the throttle is off to rest the motors after a stall.</summary>
        public bool Resting => clock < restUntil;
        private bool hotClimb;
        internal bool CoolingOnClimb => hotClimb && Resting;

        /// <summary>How many times in a row the train wouldn't move under power: reset once it does.</summary>
        public int Stalls { get; private set; }

        /// <summary>Set once trying hasn't moved the train far enough (<see cref="ControlTuning.GiveUpAfter"/>); cleared by <see cref="ForgetTries"/>.</summary>
        public CantMove CantMove { get; private set; }

        /// <summary>Meters the train has made good while trying, since the last <see cref="ForgetTries"/>.</summary>
        public double Progress => odometer;

        // The watch on a train that won't move: time spent trying, the meters made good, and a
        // sample of both every few seconds (a fixed ring: no allocation as it runs).
        private const int Samples = 64;
        private const double SampleEvery = 5;
        private readonly double[] sampleAt = new double[Samples];
        private readonly double[] sampleRun = new double[Samples];
        private int sampleCount;
        private int sampleNext;
        private double tryClock;
        private double odometer;
        private double nextSample;
        private double gripBound;
        private double powerBound;

        /// <summary>
        /// Starts the watch on a train that won't move afresh: a new order.
        /// Not <see cref="Reset"/>, which a hold calls every tick: a train
        /// rolling back, stopped, and tried again is still the same try.
        /// </summary>
        public void ForgetTries()
        {
            CantMove = CantMove.No;
            sampleCount = 0;
            sampleNext = 0;
            tryClock = 0;
            odometer = 0;
            nextSample = 0;
            gripBound = 0;
            powerBound = 0;
        }

        /// <summary>
        /// One tick of trying to move the train: the meters made good, what
        /// held it back (the rail's grip, or the loco's power), and whether
        /// it has made too little of a fair try.
        /// </summary>
        private void Watch(ControlInput input, double speed)
        {
            var t = Tuning;
            if (CantMove != CantMove.No || input.Target < t.GiveUpTarget || input.ToStop < t.GiveUpStopClear || input.Dt <= 0)
                return;
            tryClock += input.Dt;
            odometer += speed * input.Dt;
            var gripProjected = speed >= 0.25 && throttle >= 0.15 && input.GripShare > 0
                ? input.GripShare * (throttle + t.GripStep) / throttle
                : input.GripShare;
            if (input.Slipping || input.GripShare > t.GripEaseFrom || gripProjected > t.GripNextMost)
                gripBound += input.Dt;
            else if (Resting || throttle >= 0.9 || input.AmpsShare > AmpsEase(input) || HeatThrottleCap(input) < 1)
                powerBound += input.Dt;
            if (tryClock >= nextSample)
            {
                sampleAt[sampleNext] = tryClock;
                sampleRun[sampleNext] = odometer;
                sampleNext = (sampleNext + 1) % Samples;
                sampleCount = Math.Min(Samples, sampleCount + 1);
                nextSample = tryClock + SampleEvery;
            }
            // The newest sample at least the window back.
            var since = double.NaN;
            for (var i = 0; i < sampleCount; i++)
            {
                var k = (sampleNext - 1 - i + Samples) % Samples;
                if (sampleAt[k] <= tryClock - t.GiveUpAfter)
                {
                    since = sampleRun[k];
                    break;
                }
            }
            if ((!double.IsNaN(since) && odometer - since < t.GiveUpRun) || odometer < -t.GiveUpRollBack)
                CantMove = gripBound > 0 && gripBound >= powerBound ? CantMove.Grip : powerBound > 0 ? CantMove.Power : CantMove.Unknown;
        }

        /// <summary>Set by the last update when it held the train to let the brakes come off before taking power.</summary>
        public bool WaitingForAir { get; private set; }

        /// <summary>Whether a departure air-wait is latched until air is ready and hand brakes are off.</summary>
        public bool DepartureWaiting => departureWait;

        internal bool FirstUpdate => double.IsNaN(lastSpeed);

        // Keep the handoff guarded until there is positive forward motion.
        internal bool GuardedStart { get; private set; }
        internal bool PullReady { get; private set; }
        private double pullWait;

        internal bool StartingUphill => gradeStart != GradeStart.None || clock < gradeSandUntil;

        /// <summary>Set by the last update when the train rolled during a latched departure wait and full brakes were reapplied.</summary>
        public bool RollingDuringAirWait { get; private set; }

        /// <summary>Distance crept during the current departure air wait, m.</summary>
        public double AirWaitCreep => waitCreepMeters;

        /// <summary>Set by the last update when, starting uphill, it took up power against the brakes still on.</summary>
        public bool TakingUpPower { get; private set; }

        private bool departureWait;
        private bool rollReapply;
        private double waitCreepMeters;

        public void Reset()
        {
            throttle = 0;
            integral = 0;
            braking = false;
            downhillAirSet = false;
            bailLatchedOff = false;
            heldDescentFor = 0;
            departureWait = false;
            downhillCoastFor = 0;
            rollReapply = false;
            waitCreepMeters = 0;
            RollingDuringAirWait = false;
            lastSpeed = double.NaN;
            acceleration = 0;
            lastOver = double.NaN;
            overRate = 0;
            lastTarget = double.NaN;
            targetRate = 0;
            curveWas = false;
            notSlowingFor = 0;
            independentSaturatedFor = 0;
            slip.Ceiling = 1;
            slip.Hold = 0;
            slip.LastLevel = 0;
            slip.WasSlipping = false;
            continuousSand = false;
            testingUnsanded = false;
            continuousSandStartedAt = double.NegativeInfinity;
            continuousSandNextTest = double.NegativeInfinity;
            continuousSandEndedAt = double.NegativeInfinity;
            continuousSandTestWait = 0;
            continuousSandTestSpeed = 0;
            gripStallFor = 0;
            sandBurstUntil = double.NegativeInfinity;
            sandCooldownUntil = double.NegativeInfinity;
            slideCeiling = 1;
            slideUntil = double.NegativeInfinity;
            wasSliding = false;
            lastSlideLevel = 0;
            ResetProbe();
            GuardedStart = PullReady = false;
            pullWait = 0;
            gradeStart = GradeStart.None;
            gradeSandUntil = double.NegativeInfinity;
        }

        /// <summary>
        /// The controls for holding the train where it stands: the loco
        /// brake, and the train brake as tuned. Under slow air that is the
        /// brake as it is set, or more: <paramref name="firm"/> for a long
        /// stand, and whatever stops a train still moving at
        /// <paramref name="speed"/>, m/s.
        /// </summary>
        public ControlOutput Held(ControlCapabilities caps, bool firm = false, double speed = 0, double grade = 0)
        {
            // On a grade, the whole train brake from the first: on wet rail half of it lets the
            // wheels slide and the train creep, and once sliding no more brake stops it.
            if (Math.Abs(grade) >= Tuning.GradeStartFrom)
                holdHard = true;
            if (!caps.HasTrainBrake && !caps.HasBackupTrainBrake)
                airSet = 0;
            if (airSet <= 0.01)
            {
                bailLatchedOff = false;
                heldDescentFor = 0;
                downhillAirSet = false;
            }
            double train = 0;
            if (caps.HasTrainBrake)
            {
                if (caps.PreferIndependent && !firm && Math.Abs(speed) <= Tuning.HoldSetAbove && airSet <= 0)
                {
                    // Standing or nearly stopped on an independent-only cut: hold on the loco brake alone.
                    train = 0;
                }
                else if (caps.SlowAir)
                {
                    var moving = Math.Abs(speed);
                    var wanted = moving > Tuning.HoldFullAbove || ((firm || moving > Tuning.HoldCreep) && Math.Abs(grade) >= Tuning.GradeStartFrom) ? 1
                        : firm || moving > Tuning.HoldSetAbove ? Tuning.HoldTrainBrake
                        : 0;
                    if (airSet < wanted)
                    {
                        airSet = wanted;
                        airSetAt = clock;
                    }
                    train = airSet;
                }
                else
                {
                    // Creeping on the hold (wet rail on a grade): all the brake, until it next takes power.
                    if (Math.Abs(speed) > Tuning.HoldCreep)
                        holdHard = true;
                    train = holdHard ? 1 : Tuning.HoldTrainBrake;
                }
            }
            else if (caps.HasBackupTrainBrake)
            {
                // Light engine: hold on independent alone; engage backup automatic only on a fast runaway.
                var moving = Math.Abs(speed);
                if (moving > Tuning.HoldFullAbove)
                {
                    if (airSet < 1)
                    {
                        airSet = 1;
                        airSetAt = clock;
                    }
                    train = airSet;
                }
                else if (moving < Tuning.StandingBelow)
                {
                    airSet = 0;
                }
                else
                {
                    train = airSet;
                }
            }
            return new ControlOutput
            {
                TrainBrake = train,
                LocoBrake = 1,
                FinishGradeStop = caps.SlowAir && (firm || Math.Abs(speed) > Tuning.HoldCreep) && train >= 1 && Math.Abs(grade) >= Tuning.GradeStartFrom
                    && Math.Abs(speed) < 0.1,
            };
        }

        public ControlOutput Update(ControlInput input, ControlCapabilities caps)
        {
            hotLimited = false;
            chest.Observe(input.ChestKnown ? input.ChestPressure : double.NaN, input.ChestKnown ? input.FeedPressure : double.NaN,
                input.GripShare, input.GripForce, Math.Abs(input.Speed) < 0.05, input.Slipping, input.Dt);
            var output = UpdateControls(input, caps);
            output.HotMotors = hotLimited;
            lastTrainBrake = output.TrainBrake;
            output.CutoffTrim = SteamCutoffTrim(input);
            return output;
        }

        /// <summary>
        /// A steam loco's cutoff kept short after a slip, coming back once the
        /// wheels have held a while. Set on the slip whatever the regulator: shut,
        /// the reverser drops into the corner all the same (<see cref="SteamGear.Reverser"/>).
        /// </summary>
        private double SteamCutoffTrim(ControlInput input)
        {
            var t = Tuning;
            if (!chest.Known)
            {
                cutoffTrim = 0;
                return 0;
            }
            if (input.Slipping)
            {
                cutoffTrim = t.CutoffTrimOnSlip;
                trimUntil = clock + t.CutoffTrimHold;
            }
            else if (clock >= trimUntil)
                cutoffTrim = Math.Max(0, cutoffTrim - t.CutoffTrimRecovery * input.Dt);
            return cutoffTrim;
        }

        /// <summary>The pull, N, that holds the train where it stands on <paramref name="uphill"/>; NaN when its mass is unknown.</summary>
        private double HoldingPull(ControlInput input) =>
            input.TrainMass > 0 ? input.TrainMass * 9.81 * (Math.Max(0, input.Uphill) + Tuning.StartRolling) : double.NaN;

        /// <summary>
        /// For a steam start up a grade: the chest gauge pressure, bar, to take up
        /// against the brakes (NaN to work the regulator as for any loco, while the
        /// pull per bar isn't learned yet or the figures aren't known), and whether
        /// the rail can hold the train at all.
        /// </summary>
        private double SteamStartChest(ControlInput input, out bool railHolds)
        {
            var t = Tuning;
            railHolds = true;
            var hold = HoldingPull(input);
            if (!chest.Known || double.IsNaN(hold) || input.GripForce <= 0)
                return double.NaN;
            if (hold > t.StartGripMost * input.GripForce)
            {
                railHolds = false;
                return double.NaN;
            }
            var pull = Math.Max(hold * t.StartPullOver, hold + t.StartPullMargin * input.GripForce);
            pull = Math.Max(hold, Math.Min(pull, t.StartPullMost * input.GripForce));
            return chest.ChestFor(pull);
        }

        /// <summary>
        /// Rail adhesion under which the brake feels for the rail (<see cref="RollingBrakeCap"/>), wheel-slide
        /// flickers are ignored, and downgrades are taken slower (Engineer.SnowDowngradeSpeed): snow drifts,
        /// which read 0.20 to 0.30. Dry (1.0) and wet (0.50) rail, DVSeasons winter wetness (0.50 or more)
        /// and wet rail under autumn leaves at DVSeasons' default (0.40) brake as 0.19.0 did; wet leaves at
        /// its lowest setting (0.325) count as snow (2026-12-05).
        /// </summary>
        public const double SnowAdhesion = 0.35;

        /// <summary>Below this grip, loaded cars can slide even at the brake setting needed to hold speed.</summary>
        internal const double DeepSnowAdhesion = 0.25;

        // Whether hot motors held the power back on this tick.
        private bool hotLimited;

        /// <summary>
        /// The generator band's lower edge now: <see cref="ControlTuning.AmpsEaseFrom"/>,
        /// slid down toward <see cref="ControlTuning.MotorAmpsFloor"/> as traction motors heat.
        /// </summary>
        private double AmpsEase(ControlInput input)
        {
            var t = Tuning;
            if (!input.MotorCurrentKnown || input.MotorHeat <= t.MotorEaseFrom)
                return t.AmpsEaseFrom;
            var f = Math.Min(1, (input.MotorHeat - t.MotorEaseFrom) / Math.Max(1e-6, t.MotorEaseSpan));
            return t.AmpsEaseFrom - f * (t.AmpsEaseFrom - Math.Min(t.AmpsEaseFrom, t.MotorAmpsFloor));
        }

        /// <summary>The band's upper edge, the same distance above <see cref="AmpsEase"/> as the cool band's.</summary>
        private double AmpsMost(ControlInput input) => AmpsEase(input) + (Tuning.AmpsMost - Tuning.AmpsEaseFrom);

        /// <summary>
        /// The most throttle heat allows: from <see cref="ControlTuning.MotorEaseFrom"/> for a
        /// drivetrain without a current reading, and only as a backstop for traction motors.
        /// </summary>
        private double HeatThrottleCap(ControlInput input) => Tuning.HeatCap(input.MotorHeat, input.MotorCurrentKnown);

        private void ResetProbe()
        {
            capProbe = 0;
            probeTop = 1;
            slideLevel = 1;
        }

        /// <summary>
        /// The brake cap while rolling: the adhesion cap (more when urgent), on snow (<see cref="SnowAdhesion"/>)
        /// let rise at <see cref="SpeedControllerTuning.BrakeProbeRate"/> while the brake wanted is more
        /// than it and no wheel slides, never past where a slide began this application, and
        /// always under the slide limiter's ceiling.
        /// </summary>
        private double RollingBrakeCap(ControlInput input, double adhesion, double adhesionBrakeCap, bool urgent, double wanted)
        {
            var cap = urgent && !input.WheelSliding ? Math.Min(1.0, adhesionBrakeCap + 0.20) : adhesionBrakeCap;
            // What it found holds through a brief release (holding a speed down a grade);
            // a new application after a while off feels for the rail afresh.
            if (clock - probeUsedAt > 10)
                ResetProbe();
            probeUsedAt = clock;
            if (adhesion >= SnowAdhesion)
                return Math.Min(slideCeiling, cap);
            var probed = Math.Min(probeTop, cap + capProbe);
            // Down a snowy grade, over the target and still gaining, once a slide has shown where the rail
            // gives: a little past it, sliding partly, rather than backing off and letting the train run on.
            var slowing = adhesion < DeepSnowAdhesion && input.Speed > input.Target + Tuning.SnowSpeedBand ? 0.05 : 0.02;
            if (slideLevel < 1 && input.Uphill <= -Tuning.SnowGradeFrom && acceleration > -slowing && wanted > probed + 0.01)
                return Math.Min(1.0, Math.Max(probed, slideLevel + Tuning.SnowGradeSlideMargin));
            var feeling = wanted > probed + 0.01 && !input.WheelSliding && clock >= slideUntil;
            if (feeling && cap + capProbe < probeTop)
                capProbe += Tuning.BrakeProbeRate * input.Dt;
            if (feeling && probeTop < 1 && clock >= slideUntil + Tuning.BrakeProbeRetryAfter && cap + capProbe >= probeTop)
                probeTop = Math.Min(1, probeTop + Tuning.BrakeProbeRetryRate * input.Dt);
            return Math.Min(slideCeiling, Math.Min(probeTop, cap + capProbe));
        }

        private double FinalSlowAir(ControlInput input, ControlCapabilities caps, bool behindTheCurve,
            double slowFirstSet, double slowMaxSet)
        {
            var t = Tuning;
            var speed = input.Speed;
            // Long, level European approaches can enter the final curve with
            // the first reduction still travelling. Give it time to arrive,
            // then increase by a step only if measured braking is inadequate.
            var room = input.ToStop - t.FinalStopDistance - speed * t.FinalBrakeLead;
            // Keep a reduction already in progress through the 60 m
            // transition. Inside the release window require measured
            // braking to cover the remaining distance before deferring
            // full service. The final 20 m retain the normal spot logic.
            var continuing = airSet > 0 && input.ToStop > 20;
            var caught = continuing && speed * speed <= -2 * room * acceleration;
            var canWait = (input.ToStop >= 60 || (continuing && input.ToStop > t.AirLetGoDistance))
                && speed * speed <= 2 * room * (t.AirFinalDeceleration + 0.03);
            if (caps.GraduatedRelease && behindTheCurve && !input.Halt && !input.Tight
                && input.Uphill >= -0.002 && !downhillAirSet && room > 0
                && speed - input.Target < t.AirUrgentOverspeed && (caught || canWait))
            {
                if (!input.WheelSliding && airSet < slowMaxSet && (airSet <= 0
                    || (clock - airSetAt >= AirBuildWait(input.CarCount) && -acceleration < speed * speed / (2 * room))))
                {
                    airSet = airSet > 0 ? Math.Min(slowMaxSet, airSet + t.AirStep) : slowFirstSet;
                    airSetAt = clock;
                }
                return airSet;
            }
            // Slow air: the last meters are the loco brake's; a train application now would
            // bite after the stop, and only have to come off again before it can start.
            // Unless the loco brake isn't enough: the train well behind its curve (a stop
            // that turned up inside the braking distance), past the mark and still
            // moving, or not slowing at all (a grade). Never step higher while wheels slide.
            notSlowingFor = speed > 0.3 && acceleration > -0.01 ? notSlowingFor + input.Dt : 0;
            if (!input.WheelSliding && airSet < slowMaxSet && speed > 0.3 && (behindTheCurve || input.ToStop <= 0 || notSlowingFor > t.AirFinalPatience))
            {
                airSet = Math.Max(airSet, slowMaxSet);
                airSetAt = clock;
            }
            // With cars the loco brake is light: slowing less than it takes to stop at the mark,
            // the train brake is stepped up (or set), a step at a time.
            else if (!input.WheelSliding && caps.HasTrainBrake && airSet < slowMaxSet && speed > 0.3 && clock - airSetAt > t.AirFinalStepWait
                && -acceleration < speed * speed / (2 * Math.Max(0.5, input.ToStop - t.FinalStopDistance)))
            {
                airSet = airSet > 0 ? Math.Min(slowMaxSet, airSet + t.AirStep) : slowFirstSet;
                airSetAt = clock;
            }
            return airSet;
        }

        private double FinalStockOrIndependent(ControlInput input, ControlCapabilities caps, bool behindTheCurve,
            double slowFirstSet, double slowMaxSet, double rawFinal, double rollingCap)
        {
            if (caps.HasTrainBrake && !caps.PreferIndependent)
                return Math.Min(rawFinal, rollingCap);
            var t = Tuning;
            var speed = input.Speed;
            // Independent-only safety backup:
            // - Short cut with cars behind (PreferIndependent && HasTrainBrake): engage automatic if full independent can't meet neededDecel.
            // - Light engine (!HasTrainBrake && HasBackupTrainBrake): every axle is already on the independent, so automatic is strictly a
            //   last-resort emergency backup (far past the mark while still moving fast, or independent truly failing to decelerate at all).
            if (caps.PreferIndependent && caps.HasTrainBrake)
            {
                var cylReady = !caps.ManualLapLocoBrake || input.LocoBrakeCylinderShare < 0 || input.LocoBrakeCylinderShare >= 0.85;
                var satWait = caps.ManualLapLocoBrake && input.LocoBrakeCylinderShare < 0 ? t.ManualLapBackupWait : t.IndependentBackupWait;
                if (cylReady && !input.WheelSliding)
                    independentSaturatedFor += input.Dt;
                var neededDecel = speed > 0 ? speed * speed / (2 * Math.Max(1.0, input.ToStop - t.FinalStopDistance)) : 0;
                var emergencyPast = input.ToStop <= 0 && speed > 1.0;
                var failingToStop = independentSaturatedFor >= satWait && speed > 0.8 && (-acceleration < neededDecel || behindTheCurve);
                if (!input.WheelSliding && (emergencyPast || failingToStop))
                {
                    airSet = Math.Max(airSet, behindTheCurve || input.ToStop <= 0 ? slowMaxSet : slowFirstSet);
                    airSetAt = clock;
                }
            }
            else if (!caps.HasTrainBrake && caps.HasBackupTrainBrake)
            {
                var cylReady = !caps.ManualLapLocoBrake || input.LocoBrakeCylinderShare < 0 || input.LocoBrakeCylinderShare >= 0.85;
                var satWait = caps.ManualLapLocoBrake && input.LocoBrakeCylinderShare < 0 ? t.ManualLapBackupWait : t.IndependentBackupWait;
                if (cylReady && !input.WheelSliding && rollingCap >= 0.99)
                    independentSaturatedFor += input.Dt;
                var emergencyPast = input.ToStop <= -5.0 && speed > 2.0;
                var brakeFailed = independentSaturatedFor >= satWait && speed > 2.0 && -acceleration < 0.10;
                if (!input.WheelSliding && (emergencyPast || brakeFailed))
                {
                    airSet = 1;
                    airSetAt = clock;
                }
            }
            return airSet;
        }

        private ControlOutput UpdateControls(ControlInput input, ControlCapabilities caps)
        {
            var t = Tuning;
            if (input.RailAdhesion > 0 && input.RailAdhesion < SnowAdhesion && input.WheelSliding && input.WheelSlideLevel < t.SnowSlideFrom)
            {
                input.WheelSliding = false;
                input.LocoWheelSliding = false;
            }
            var output = new ControlOutput();
            var speed = input.Speed;
            clock += input.Dt;
            // A steam cut can crawl through several strokes without ever reaching
            // the motor stall reset speed. Count signed train motion, including
            // rollback between pulls, before any brake or slip handling returns.
            // The speedometer can report +0.036 m/s on a secured, stationary
            // consist. Ignore forward readings in the standing band.
            steamStallRun = stalledFor > 0 && chest.Known && !input.MotorCurrentKnown
                ? steamStallRun + (speed >= Engineer.StandingSpeed || speed < 0 ? speed * input.Dt : 0) : 0;
            if (steamStallRun >= 0.5 && !input.Slipping)
            {
                steamStallRun = stalledFor = 0;
                Stalls = 0;
            }
            PullReady = false;
            if (speed >= t.StandingBelow || input.Halt || input.Uphill < t.GradeStartFrom)
                GuardedStart = false;
            if (!input.ProvePull)
                pullWait = 0;
            WaitingForAir = false;
            RollingDuringAirWait = false;
            TakingUpPower = false;
            var slow = caps.SlowAir && caps.HasTrainBrake && !caps.PreferIndependent;
            if (!caps.HasTrainBrake && !caps.HasBackupTrainBrake)
                airSet = 0;
            if (airSet <= 0.01)
            {
                bailLatchedOff = false;
                heldDescentFor = 0;
                if (clock - airSetAt >= 30 || Math.Abs(speed) < t.StandingBelow)
                    downhillAirSet = false;
            }
            else if (input.Uphill < -t.AirGradeFrom)
            {
                downhillAirSet = true;
            }
            // When PreferIndependent is active, stay on the loco brake alone unless the train falls
            // clearly behind a braking curve (independent brake couldn't hold the deceleration); once
            // airSet is engaged for safety, hold it under slow-air rules until stopped/clear.
            if (caps.PreferIndependent && caps.HasTrainBrake && airSet > 0)
                slow = true;
            // On a light engine, release any prior backup automatic once standing or clearly under target.
            if (!caps.HasTrainBrake && caps.HasBackupTrainBrake && airSet > 0
                && (Math.Abs(speed) < t.StandingBelow || speed < input.Target - 0.5))
                airSet = 0;
            var overNow = speed - input.Target;
            if (!double.IsNaN(lastOver) && input.Dt > 0)
                overRate += ((overNow - lastOver) / input.Dt - overRate) * Math.Min(1, input.Dt / 2.0);
            lastOver = overNow;
            if (!double.IsNaN(lastTarget) && input.Dt > 0)
                targetRate += ((input.Target - lastTarget) / input.Dt - targetRate) * Math.Min(1, input.Dt / 2.0);
            lastTarget = input.Target;
            var aheadTarget = input.HasTargetAhead ? input.TargetAhead : input.Target;
            var curveBegun = (targetRate < -t.AirFalling && overNow > 0.1) || (slow && aheadTarget < speed - 0.3 && input.Target >= speed - 0.5);
            // Holding a steady speed with the train brake set (a downgrade): what that takes is the brake not left for a stop.
            if (slow && Math.Abs(targetRate) < 0.01 && Math.Abs(overNow) < 0.6 && aheadTarget >= speed - 0.3)
            {
                steadyFor += input.Dt;
                if (steadyFor > 10)
                    AirHolding = airSet;
            }
            else
            {
                steadyFor = 0;
            }
            var adhesion = input.RailAdhesion > 0 ? Clamp(input.RailAdhesion, 0.2, 1.0) : 1.0;
            var adhesionBrakeCap = adhesion >= 0.99 ? 1.0 : Clamp(0.15 + 0.85 * adhesion, 0.30, 1.0);
            var snowDescent = adhesion < SnowAdhesion && input.Uphill <= -t.SnowGradeFrom
                && caps.HasTrainBrake && !caps.SlowAir && !caps.PreferIndependent;
            // At 0.30 adhesion the seventh DE2 notch holds a loaded train
            // on 3%. The eighth can lock the unsanded cars. On worse rail
            // the grade itself can take more than the cars have in grip.
            var snowHolding = 0.20 - t.SnowGradeBrake * input.Uphill;
            var snowLimit = Math.Max(0.20 + 1.45 * adhesion, Math.Min(0.55, snowHolding));
            var needSandBrake = snowDescent && (snowHolding > snowLimit || adhesion < DeepSnowAdhesion && overNow > 0.3)
                && !input.LocoWheelSliding
                && (!input.SandLevel.HasValue || input.SandLevel.Value >= t.SandLowShare);
            var urgent = input.ToStop <= 0 || speed - input.Target > 3.0;
            var slowFirstSet = adhesion < 0.75 ? Math.Max(0.22, t.AirFirstSet * (0.4 + 0.6 * adhesion)) : t.AirFirstSet;
            var slowMaxSet = adhesion < 0.75 && input.ToStop > 0 ? Math.Max(slowFirstSet, adhesionBrakeCap) : 1.0;

            // Behind an American brake valve, European freight distributors
            // reach a loaded cylinder pressure in about 20 s. Stepping up at
            // every three-second interval while the rear is filling leaves
            // a full service application that cannot be eased from the cab.
            // Start near the force that balances the descent. Leave full
            // service available if gaining after the build or running long.
            var mixedDescent = slow && caps.EuropeanCars && !caps.GraduatedRelease
                && input.Uphill < -t.AirGradeFrom && input.ToStop <= 550 && !input.Tight;
            // At a crawl a fixed lead can stop the train just outside
            // the waypoint and force a new charge for the last few meters.
            var mixedLead = Clamp(speed * t.AirGradeLead, 4, 8);
            if (mixedDescent && input.ToStop > mixedLead && !input.Halt && !input.Hold
                && overNow < 2 && (airSet <= 0 || clock - airSetAt < 20 || acceleration < 0 || overNow < t.BrakeOnOverspeed))
            {
                // A longer pipe continues to fall after lapping. Leave a
                // little more room for equalization on long loaded cuts.
                var allowance = Clamp((input.CarCount - 12) * 0.0025, 0, 0.025);
                // On gentler descents the same pressure can require more
                // stretch power than a single engine has. Scale the reserve
                // with cut length and taper it out on the steepest grades.
                allowance *= 1 + 1.6 * Clamp((0.029 + input.Uphill) / 0.005, 0, 1);
                var balance = Clamp(0.14 - input.Uphill * 13.5 - allowance, t.AirFirstSet, t.AirGradeFirstMax);
                slowMaxSet = Math.Min(slowMaxSet, Math.Max(airSet, balance));
            }

            // As a braking curve begins, the brake goes on (or, already set to hold a grade, more goes on):
            // not when the train is under its target already, with power holding it up, and never stepped
            // higher while wheels are already sliding.
            // A fluctuating target can cross the curve threshold repeatedly
            // before the first reduction reaches the rear. On level approaches
            // leave further increases to the timed, measured service steps.
            // The rear cylinders can still be filling for a propagation
            // interval after the driver starts feeding the European pipe.
            var releaseHorizon = t.AirLetGoFar + (slow && caps.GraduatedRelease
                ? Math.Max(0, speed) * AirBuildWait(input.CarCount) : 0);
            var approachingOnLevel = input.Uphill >= -0.002 && input.ToStop > t.AirLetGoDistance
                && input.ToStop < Math.Max(t.AirLetGoFar + 30, releaseHorizon) && !input.Tight && !input.Halt;
            if (slow && curveBegun && !curveWas && overNow > 0 && !input.WheelSliding
                && (!approachingOnLevel || airSet <= 0 || overNow > t.AirUrgentOverspeed))
            {
                var nextAir = airSet > 0 ? Math.Min(slowMaxSet, airSet + t.AirStep) : slowFirstSet;
                if (nextAir > airSet)
                {
                    airSet = nextAir;
                    airSetAt = clock;
                }
            }
            curveWas = curveBegun;
            // Acceleration, smoothed over about a second, to see the target coming.
            if (!double.IsNaN(lastSpeed) && input.Dt > 0)
                acceleration += ((speed - lastSpeed) / input.Dt - acceleration) * Math.Min(1, input.Dt / 1.0);
            lastSpeed = speed;
            // A loaded descent can still be slowing, yet run past the mark
            // with the engine bailed off. Once the cars have had time to
            // respond, retain engine braking if the measured stop falls short
            // of the required deceleration. Leave adhesion limits in charge.
            if (slow && input.Uphill < -t.AirGradeFrom && airSet >= 0.8
                && clock - airSetAt >= AirBuildWait(input.CarCount) && speed > 0.35
                && input.ToStop > 0 && input.ToStop < t.AirLetGoFar && overNow > t.BrakeOnOverspeed
                && speed * speed > -2 * acceleration * Math.Max(1, input.ToStop - t.FinalStopDistance))
                bailLatchedOff = true;

            // On a long steady held descent (well away from the stop, before the stop's braking curve
            // begins), once the cars' brakes have caught the grade and held/slowed the train under
            // target + 1 m/s for 5 s, unlatch bail-off so the engine's tires don't overheat.
            // Also unlatch once the train drops below target while still decelerating (> 20 m out)
            // so the engine doesn't drag locked cylinder pressure while stretch-braking under power.
            if (slow && bailLatchedOff && airSet > 0.01 && overNow < -0.3 && acceleration < -0.02 && input.ToStop > 20.0)
            {
                bailLatchedOff = false;
                heldDescentFor = 0;
            }
            else if (slow && bailLatchedOff && airSet > 0.01 && overNow <= 1.0 && acceleration <= -0.02
                && Math.Abs(targetRate) < 0.01 && input.ToStop > 300.0)
            {
                heldDescentFor += input.Dt;
                if (heldDescentFor >= 5.0)
                {
                    bailLatchedOff = false;
                    heldDescentFor = 0;
                }
            }
            else
            {
                heldDescentFor = 0;
            }

            // Within 2 m of the stop and standing is there: the engineer counts it arrived too.
            if (input.Hold || (input.ToStop <= t.FinalStopDistance + 0.5 && Math.Abs(speed) < 0.3)
                || (input.Target <= 0.01 && Math.Abs(speed) < 0.3 && (input.Halt || double.IsPositiveInfinity(input.ToStop))))
            {
                notSlowingFor = 0;
                independentSaturatedFor = 0;
                departureWait = false;
                rollReapply = false;
                waitCreepMeters = 0;
                var held = HoldStopped(caps, speed, input.Uphill);
                held.FinishGradeStop &= !input.WheelSliding && !input.Slipping;
                var heldLowSand = input.SandLevel.HasValue && input.SandLevel.Value < t.SandLowShare;
                // At 0.3 m/s the stock bogies are still rolling. Full hold can
                // lock every axle and leave the train sliding past the mark.
                if (snowDescent && !input.Hold && speed >= Engineer.StandingSpeed)
                {
                    held.TrainBrake = snowLimit;
                    held.LocoBrake = input.LocoWheelSliding || heldLowSand ? snowLimit : 1.0;
                    held.Sand = input.WheelSliding || !heldLowSand;
                    held.FinishGradeStop = speed < 0.1 && !input.WheelSliding && !input.Slipping;
                    return held;
                }
                if (Math.Abs(speed) > t.StandingBelow
                    && (input.WheelSliding || (!heldLowSand && adhesion < t.BrakeSandAdhesion)))
                    held.Sand = true;
                return held;
            }

            // A hot notched diesel can still draw heating current in a low
            // notch below StallThrottle. Start the brake application while
            // there is forward motion left, before the slow air has to
            // catch a train rolling back with its traction fuse open.
            if (!Resting && slow && input.MotorCurrentKnown && input.Uphill >= t.GradeStartFrom
                && input.MotorHeat >= t.MotorEaseFrom + t.MotorEaseSpan
                && speed < 1 && (speed <= t.StandingBelow || acceleration < -0.01)
                && input.Target > speed + 0.2 && !input.Halt)
            {
                Stalls++;
                stalledFor = 0;
                restUntil = clock + t.StallRest;
                hotClimb = true;
                gradeStart = GradeStart.None;
                gradeSandUntil = double.NegativeInfinity;
            }

            // Resting after a stall takes precedence over releasing the train brake to charge:
            // stay held on both brakes until the rest timer ends.
            if (Resting)
            {
                Watch(input, speed);
                throttle = 0;
                integral = 0;
                output.Throttle = 0;
                output.LocoBrake = 1;
                if (Math.Abs(speed) > t.HoldCreep || (slow && input.Uphill >= t.GradeStartFrom))
                    holdHard = true;
                output.TrainBrake = !caps.HasTrainBrake ? 0 : slow ? Math.Max(airSet, holdHard ? 1 : 0) : holdHard ? 1 : t.HoldTrainBrake;
                if (slow && output.TrainBrake > airSet)
                {
                    airSet = output.TrainBrake;
                    airSetAt = clock;
                }
                return output;
            }

            // Catch a failed handoff before slow air has to stop a rolling
            // train, even if we made substantial progress before cooling.
            if (GuardedStart && speed <= -Engineer.StandingSpeed)
            {
                CantMove = CantMove.Grip;
                throttle = integral = 0;
                return Held(caps, firm: true, speed: speed, grade: input.Uphill);
            }

            // A wet breakaway that rolls back despite sand cannot wait for
            // the normal 5 m progress check. Catch it while the cars can
            // still be secured, before the wrong-way stop resets take-up.
            if (slow && !caps.ContinuousThrottle && input.Uphill >= t.GradeStartFrom
                && clock < gradeSandUntil && speed < -0.05 && adhesion < t.PoorRailAdhesion
                && input.Target > 0.01 && !input.Halt)
            {
                CantMove = CantMove.Grip;
                throttle = integral = 0;
                return Held(caps, firm: true, speed: speed, grade: input.Uphill);
            }

            // Departure wait latch: enters at a standstill when brakes are dragging, or whenever hand
            // brakes are on / being set, and stays latched until air is ready and hand brakes are off.
            // Outside this latch, moving service applications (car cylinders > 0.35 bar) proceed normally.
            if (!input.BrakesDragging && !input.HandbrakesOn && !input.HoldForHandbrakes
                && !(slow && rollReapply && Math.Abs(speed) >= 0.05))
            {
                departureWait = false;
                rollReapply = false;
                waitCreepMeters = 0;
            }
            else if (Math.Abs(speed) < 0.05 || input.HandbrakesOn || input.HoldForHandbrakes)
            {
                departureWait = true;
            }

            // A charged train can start with only the independent holding it.
            // Build pull before releasing it even when there is no pipe wait.
            var steamAir = input.ChestKnown && caps.SlowAir && caps.HasTrainBrake;
            if ((slow || steamAir) && !departureWait && input.Uphill >= t.GradeStartFrom && input.Target > 0.01
                && !input.Halt && (gradeStart == GradeStart.Against
                    || (gradeStart == GradeStart.None && throttle <= 0 && speed > -t.StandingBelow && speed < 0.05)))
                departureWait = true;

            if (departureWait)
            {
                downhillCoastFor = 0;
                braking = false;
                WaitingForAir = true;
                var uphillStart = caps.HasTrainBrake && input.Uphill >= t.GradeStartFrom && !input.HandbrakesOn && !input.HoldForHandbrakes;
                var validUphillPull = uphillStart && gradeStart != GradeStart.None && speed > 0;
                if (!validUphillPull && input.Dt > 0)
                    waitCreepMeters += Math.Abs(speed) * input.Dt;
                // Hysteresis on rolling during a wait: reapply full brakes once roll exceeds
                // AirWaitRollReapplySpeed (0.25 m/s) and hold them until stopped (< 0.05 m/s),
                // unless the brake pipe is empty (< 1.5 bar) with all hand brakes already set
                // (venting an empty pipe can't brake and only prevents it from ever charging).
                if (validUphillPull || input.PipeEmptyForBrake || Math.Abs(speed) < 0.05)
                    rollReapply = false;
                else if (Math.Abs(speed) >= t.AirWaitRollReapplySpeed
                    // An uphill cut already rolling against its hand brakes
                    // must stop before we let them off to take up power.
                    || ((steamAir || (slow && !caps.ContinuousThrottle))
                        && input.Uphill >= t.GradeStartFrom && speed <= -Engineer.StandingSpeed
                        && input.HandbrakesOn && !input.HoldForHandbrakes))
                    rollReapply = true;

                if (rollReapply)
                {
                    throttle = 0;
                    integral = 0;
                    gradeStart = GradeStart.None;
                    holdHard = true;
                    if (caps.HasTrainBrake)
                    {
                        airSet = 1;
                        airSetAt = clock;
                    }
                    RollingDuringAirWait = true;
                    return new ControlOutput
                    {
                        Throttle = 0,
                        TrainBrake = caps.HasTrainBrake ? 1 : 0,
                        LocoBrake = 1,
                    };
                }
                if (input.HoldForHandbrakes)
                {
                    // Setting hand brakes on a grade before releasing the train brake to charge:
                    // keep the train brake applied until the hand brakes are on.
                    throttle = 0;
                    integral = 0;
                    gradeStart = GradeStart.None;
                    if (caps.HasTrainBrake && airSet < t.HoldTrainBrake)
                    {
                        airSet = t.HoldTrainBrake;
                        airSetAt = clock;
                    }
                    return new ControlOutput
                    {
                        Throttle = 0,
                        TrainBrake = caps.HasTrainBrake ? (slow ? airSet : holdHard ? 1 : t.HoldTrainBrake) : 0,
                        LocoBrake = 1,
                    };
                }
                if (input.ProvePull && (slow || steamAir) && input.Target > 0.01 && !input.Halt && !input.PowerCut)
                {
                    GuardedStart = true;
                    airSet = 0;
                    var pull = input.GripForce * Math.Max(input.GripShare, input.UnsandedGripShare);
                    // On wet rail or a steep dry restart the take-up limit can
                    // be reached a notch before the grade is held. Start sand
                    // with power, but prove the pull against actual live grip.
                    var hold = HoldingPull(input);
                    var wet = adhesion < t.PoorRailAdhesion;
                    var sand = (wet || hold > input.GripForce * t.GripTakeUp)
                        && (!input.SandLevel.HasValue || input.SandLevel.Value >= t.SandLowShare);
                    var overGrip = input.GripShare > t.GripMost;
                    if (input.AmpsShare > AmpsMost(input))
                        CantMove = CantMove.Power;
                    else if (input.Slipping || (overGrip && !(wet && sand && throttle > 0)))
                        CantMove = CantMove.Grip;
                    // A steam regulator can already be shut with the chest full.
                    else if (!overGrip && pull >= hold && (throttle > 0 || (steamAir && input.ChestPressure > 1)))
                    {
                        // Keep the proven notch through the handoff instead
                        // of asking for another notch on the release tick.
                        gradeStart = GradeStart.Releasing;
                        // Prove the wet notch with the cars still secured.
                        // The independent alone may not hold during priming.
                        if (wet && sand && releaseProbeFor < 0.6)
                        {
                            releaseProbeFor += input.Dt;
                            TakingUpPower = true;
                            return new ControlOutput { Throttle = throttle, LocoBrake = 1, Sand = true };
                        }
                        PullReady = true;
                        if (sand)
                            gradeSandUntil = clock + t.GradeStartSandFor;
                        return new ControlOutput { Throttle = throttle, LocoBrake = 1, Sand = sand };
                    }
                    else if (!overGrip && gradeStart != GradeStart.Releasing)
                    {
                        var takeUp = TakeUpPower(input, true, caps.ContinuousThrottle);
                        TakingUpPower = true;
                        takeUp.Sand = sand && takeUp.Throttle > 0;
                        return takeUp;
                    }
                    else if ((pullWait += input.Dt) < t.RailShortFor)
                    {
                        releaseProbeFor = 0;
                        TakingUpPower = true;
                        return new ControlOutput { Throttle = throttle, LocoBrake = 1, Sand = sand };
                    }
                    else
                        CantMove = CantMove.RailWontHold;
                    throttle = integral = 0;
                    return Held(caps, firm: true, speed: speed, grade: input.Uphill);
                }
                // Don't spend a long recharge working steam against the brakes.
                // A vulnerable cut is secured above. The light engine holds on
                // the independent, then takes up its chest once the cars are free.
                if (steamAir && uphillStart && input.BrakesDragging && !input.HandbrakesOn)
                {
                    throttle = integral = airSet = 0;
                    gradeStart = GradeStart.None;
                    return new ControlOutput { LocoBrake = 1 };
                }
                if (uphillStart)
                {
                    // No speed asked for yet (an order's first tick): the brakes stay on, never let off unpowered.
                    if (input.Target <= 0.01)
                    {
                        throttle = 0;
                        integral = 0;
                        gradeStart = GradeStart.None;
                        return new ControlOutput { LocoBrake = 1, TrainBrake = slow ? airSet : holdHard ? 1 : t.HoldTrainBrake };
                    }
                    return TakeUpPower(input, slow || steamAir, caps.ContinuousThrottle);
                }
                throttle = 0;
                integral = 0;
                airSet = 0;
                gradeStart = GradeStart.None;
                return new ControlOutput
                {
                    LocoBrake = 1,
                    // Restore only the low-speed taper of the set hand brakes
                    // while charging. Never add braking to a rolling departure.
                    FinishGradeStop = slow && input.HandbrakesOn && input.Uphill < -t.GradeStartFrom
                        && Math.Abs(speed) < 0.1 && !input.WheelSliding && !input.Slipping,
                };
            }
            if (gradeStart != GradeStart.None)
            {
                // On wet rail a notched diesel can exceed adhesion in first
                // notch without a slip indication while the brake holds it.
                // Let sand reach the wheels before handing off to the running
                // grip limiter, which otherwise cuts that notch to neutral.
                var wetStart = slow && !caps.ContinuousThrottle && gradeStart == GradeStart.Releasing
                    && input.Uphill >= t.GradeStartFrom && adhesion < t.PoorRailAdhesion
                    && speed < 0.05 && input.Target > 0.01 && !input.Halt && !input.PowerCut;
                if (wetStart && throttle > 0 && (releaseProbeFor > 0
                    || Math.Max(input.GripShare, input.UnsandedGripShare) >= t.GripTakeUp))
                {
                    var sand = !input.SandLevel.HasValue || input.SandLevel.Value >= t.SandLowShare;
                    var pull = input.GripForce * Math.Max(input.GripShare, input.UnsandedGripShare);
                    var shortPull = pull > 0 && pull < HoldingPull(input);
                    var overCurrent = input.AmpsShare > AmpsMost(input);
                    var unsafePull = input.Slipping || overCurrent || input.GripShare > t.GripMost || shortPull;
                    if (unsafePull || (sand && releaseProbeFor < 0.6))
                    {
                        releaseProbeFor += input.Dt;
                        TakingUpPower = WaitingForAir = true;
                        if (overCurrent)
                            CantMove = CantMove.Power;
                        else if (input.Slipping)
                            CantMove = CantMove.Grip;
                        else if (unsafePull && releaseProbeFor >= t.RailShortFor)
                            CantMove = CantMove.RailWontHold;
                        if (CantMove != CantMove.No)
                            throttle = 0;
                        return new ControlOutput { Throttle = throttle, LocoBrake = 1, Sand = sand && throttle > 0 };
                    }
                }
                // The cars are free: the power taken up carries on from where it stands (a steam
                // loco's from the regulator that took up its chest, shut while the brakes came off).
                throttle = Math.Max(throttle, startRegulator);
                startRegulator = 0;
                integral = Math.Max(integral, throttle);
                var startUnsanded = Math.Max(input.GripShare, input.UnsandedGripShare);
                var startPoor = adhesion < t.PoorRailAdhesion;
                var startLowSand = input.SandLevel.HasValue && input.SandLevel.Value < t.SandLowShare;
                if (!startLowSand && (input.Slipping || (startPoor && startUnsanded >= 0.70) || startUnsanded >= t.SandGripOn))
                    gradeSandUntil = clock + t.GradeStartSandFor;
                gradeStart = GradeStart.None;
            }

            // Standing while a manual gearbox is engaging from neutral or shifting (even when
            // BrakesDragging is false, e.g. a light DM1U on a grade): hold the train on its
            // independent (and train brake on a grade) while signaling demand so neutral engages 1st.
            if (input.PowerCut && speed < 0.05 && input.Target > 0.01)
            {
                braking = false;
                var train = caps.HasTrainBrake
                    ? (slow ? airSet : (Math.Abs(input.Uphill) >= t.GradeStartFrom || holdHard ? 1 : 0))
                    : 0;
                return new ControlOutput
                {
                    Throttle = Math.Max(throttle, 0.1),
                    LocoBrake = 1,
                    TrainBrake = train,
                    Sand = false,
                };
            }

            // Never let the target fall below a creep while a stop is still ahead,
            // or the train stops short and must start again. Not when ordered to
            // stand, and not with no stop ahead (the target is the target).
            var target = input.Target;
            // Slow near the stop with more brake than it needs: let the train brake go before it stalls the train short.
            // Never release near a stop on a downgrade (< -GradeStartFrom); on a heavy/full-service set coming off
            // a steep downgrade (where direct-release reservoirs are drawn down) wait until <= 2.2 m/s.
            // A short level section before a steep mark is no place to vent
            // direct-release air at speed. Wait for an actual stall risk.
            var farLetGoSpeed = input.SteepStop && downhillAirSet ? t.AirCreepSpeed
                : downhillAirSet && airSet >= 0.80 ? 2.2 : 3.0;
            // A graduated valve can start releasing while the cars still have
            // enough momentum to cover the remaining distance. Only anticipate
            // a stall on nearly level or rising track, with ample room to set again.
            // At the brake-off speed the cylinders still take seconds to vent.
            // Leave applications made on a descent alone.
            // Mixed direct-release trains need time to recharge. Only vent them
            // early after a heavy application has clearly caught a level approach.
            var caughtHeavySet = airSet >= 0.8 && input.Uphill >= 0 && acceleration < -0.12
                && input.ToStop >= 60 && speed <= 4.5;
            var stoppingShort = (caps.GraduatedRelease || caughtHeavySet) && input.Uphill >= -0.002 && !downhillAirSet
                && input.ToStop > t.AirLetGoDistance && input.ToStop < releaseHorizon && !input.Halt && !input.Tight
                && !input.WheelSliding && speed < input.Target + t.AirApplyOverspeedWithCars && acceleration < -0.05
                && speed * speed < -2 * acceleration * (input.ToStop - 20);
            // A mixed cut cannot ease the first set. Once the grade under
            // the cars has eased, a set that is stalling the train can come
            // off with a charged reserve and room to make a fresh set.
            var resetMixed = mixedDescent && input.CanResetMixedAir && downhillAirSet
                && input.Uphill > -0.015 && !input.Halt && !input.Hold && !input.WheelSliding
                && airSet >= t.AirFirstSet && clock - airSetAt >= AirBuildWait(input.CarCount)
                && input.ToStop > t.AirLetGoFar && speed > 0.05 && speed < 1
                && speed < input.Target - 1 && acceleration < -0.01;
            if (resetMixed || (slow && airSet > 0 && speed > 0.05 && input.Uphill >= -t.GradeStartFrom
                && (stoppingShort || (input.ToStop < t.AirLetGoDistance && speed < t.AirLetGoSpeed && speed < input.Target - 0.2)
                    || (input.ToStop < t.AirLetGoFar && speed < farLetGoSpeed && speed < input.Target - t.AirLetGoUnder))))
            {
                airSet = 0;
                airSetAt = clock;
            }
            var creep = slow || caps.PreferIndependent ? t.AirCreepSpeed : t.CreepSpeed;
            var finalDecel = slow ? t.AirFinalDeceleration : t.FinalDeceleration;
            if (input.FinalDeceleration > 0 && input.FinalDeceleration < finalDecel)
                finalDecel = input.FinalDeceleration;
            // Creep power at 0.6 m/s needs another eight meters to stop
            // on a loaded descent. Follow the curve all the way to zero.
            // When the grade under the consist eases, a partial European
            // application can already slow the train with the engine bailed.
            // Keep enough momentum to reach the mark without releasing it.
            var easingMixed = input.SteepStop && mixedDescent && airSet > 0 && airSet < 0.99
                && input.Uphill > -0.027 && input.ToStop > 3 && !input.Halt && !input.Hold;
            if (easingMixed)
                target = Math.Max(target, input.ToStop > 8 ? creep + 0.2 : creep);
            else if (input.SteepStop && (airSet >= 0.99 || (mixedDescent && airSet > 0)) && input.Uphill <= -0.022)
                finalDecel = Math.Min(finalDecel, 0.022);
            else if (!input.Halt && !double.IsPositiveInfinity(input.ToStop) && input.ToStop > t.FinalStopDistance)
                target = Math.Max(target, Math.Min(creep, input.ToStop));

            // Close enough to stop, allowing for the brakes to bite: on with them, at creep
            // speed or when behind the braking curve. On the curve and faster than a creep,
            // the curve does the slowing: a hard application then a release see-saws the
            // train (the first runs in game, 2026-10-19).
            var v = Math.Max(0, speed);
            var behindTheCurve = speed - input.Target > t.BrakeOnOverspeed;
            // After a direct release, a reduction to above the depleted
            // auxiliary pressure may leave every cylinder empty. Account
            // for a fresh build interval and the grade before waiting longer.
            var build = AirBuildWait(input.CarCount);
            var missingSet = slow && input.EmptyAmericanCylinders && !caps.EuropeanCars
                && !caps.GraduatedRelease && !input.Tight && airSet >= t.AirFirstSet
                && clock - airSetAt >= build && speed > 1 && overNow > 0 && acceleration >= -0.01
                && input.ToStop > 0 && input.ToStop < t.AirLetGoFar && !input.WheelSliding && !input.LocoWheelSliding
                && input.ToStop <= speed * (build + t.FinalBrakeLead)
                    + speed * speed / (2 * Math.Max(0.04, t.AirFinalDeceleration + 9.81 * input.Uphill));
            if (missingSet)
            {
                if (airSet < slowMaxSet)
                {
                    airSet = slowMaxSet;
                    airSetAt = clock;
                }
                bailLatchedOff = true;
                throttle = integral = 0;
                output.TrainBrake = airSet;
                output.LocoBrake = 1;
                return output;
            }
            // Keep the engine set through the switch from coasting to
            // braking while a second reduction travels down a depleted pipe.
            var catchDip = slow && downhillAirSet && !caps.EuropeanCars && !caps.GraduatedRelease
                && !input.SteepStop && input.ToStop <= 25 && input.Uphill < -t.GradeStartFrom
                && speed > 1 && overNow > -0.45 && (acceleration > 0.01 || overNow > 0)
                && !input.WheelSliding && !input.LocoWheelSliding;
            if ((v <= creep * 1.5 || behindTheCurve)
                && input.ToStop <= t.FinalStopDistance + v * t.FinalBrakeLead + v * v / (2 * finalDecel))
            {
                throttle = 0;
                integral = 0;
                braking = true;
                continuousSand = false;
                testingUnsanded = false;
                gripStallFor = 0;
                sandBurstUntil = double.NegativeInfinity;
                var rawFinal = slow ? (caps.HasTrainBrake ? t.LocoBrakeWithCars : 1.0)
                    : caps.HasTrainBrake && !caps.PreferIndependent ? (behindTheCurve ? 1.0 : t.FinalTrainBrakeWithCars) : 1.0;
                if (snowDescent && !urgent && speed >= t.StandingBelow)
                    rawFinal = Math.Min(rawFinal, snowLimit);
                UpdateSlideLimit(input, rawFinal, adhesion, Math.Abs(speed));
                var rollingCap = Math.Abs(speed) >= t.StandingBelow
                    ? RollingBrakeCap(input, adhesion, adhesionBrakeCap, urgent, rawFinal)
                    : 1.0;
                output.TrainBrake = slow
                    ? FinalSlowAir(input, caps, behindTheCurve, slowFirstSet, slowMaxSet)
                    : FinalStockOrIndependent(input, caps, behindTheCurve, slowFirstSet, slowMaxSet, rawFinal, rollingCap);
                // With cars, the train brake stops the train and the loco brake holds it once it stands;
                // a stop the train brake isn't making in time (behind the curve, past the mark, not
                // slowing) gets all the brake there is.
                var short_ = slow
                    ? behindTheCurve || input.ToStop <= 0 || notSlowingFor > t.AirFinalPatience
                    : input.ToStop <= 0 || speed - input.Target > t.AllBrakeBehind;
                var gainingOverFinal = input.Uphill < -t.GradeStartFrom && speed - input.Target > 1.0 && acceleration > 0.02 && airSet >= t.AirFirstSet;
                if (slow && airSet > 0.01 && gainingOverFinal)
                    bailLatchedOff = true;
                if (slow && caps.HasTrainBrake && !caps.PreferIndependent)
                {
                    var airWait = AirBuildWait(input.CarCount);
                    var urgentFinal = catchDip || bailLatchedOff
                        || (input.SteepStop && airSet >= 0.99 && input.Uphill <= -0.022 && speed <= creep * 1.5)
                        || input.ToStop <= 0
                        || speed - input.Target > t.BailBehindCurve
                        || gainingOverFinal
                        || (input.ToStop <= 20.0 && notSlowingFor > airWait);
                    var standingFinal = Math.Abs(speed) < 0.35 || input.Hold;
                    if (urgentFinal || standingFinal)
                    {
                        output.BailOff = false;
                        output.LocoBrake = 1;
                    }
                    else if (input.ToStop > 20.0)
                    {
                        // Road braking run: keep engine bailed off while the cars' brakes slow the train.
                        var bailRun = airSet > 0.01 && input.LocoMassShare <= t.BailMaxLocoMassShare;
                        output.BailOff = bailRun;
                        output.LocoBrake = bailRun ? 0 : t.LocoBrakeWithCars;
                    }
                    else
                    {
                        // Final 20 m spot: graduate the independent smoothly as needed to stop near the mark
                        // without slamming full (1.00), capped at 0.58 so 7-notch levers stay <= 4/7 (~2.1 bar).
                        var neededDecel = v > 0.2 ? v * v / (2 * Math.Max(1.0, input.ToStop - t.FinalStopDistance)) : 0;
                        var shortDecel = neededDecel - Math.Max(0, -acceleration);
                        if (airSet <= 0.01)
                        {
                            output.BailOff = false;
                            output.LocoBrake = Clamp(0.20 + neededDecel * 2.0 + Math.Max(0, shortDecel) * 2.5, 0.20, 0.58);
                        }
                        else if (shortDecel > 0.01)
                        {
                            // Keep BailOff enabled so self-lapping engines bail any full-service automatic
                            // part that would otherwise override the graduated independent spotting level.
                            output.BailOff = input.LocoMassShare <= t.BailMaxLocoMassShare;
                            output.LocoBrake = Clamp(0.25 + shortDecel * 3.5, 0.25, 0.58);
                        }
                        else
                        {
                            var bailSpot = input.LocoMassShare <= t.BailMaxLocoMassShare;
                            output.BailOff = bailSpot;
                            output.LocoBrake = bailSpot ? 0 : t.LocoBrakeWithCars;
                        }
                    }
                }
                else
                {
                    output.BailOff = false;
                    output.LocoBrake = caps.HasTrainBrake && !caps.PreferIndependent && Math.Abs(speed) >= t.StandingBelow && !short_ ? t.LocoBrakeWithCars : 1;
                }
                if (Math.Abs(speed) >= t.StandingBelow)
                {
                    output.LocoBrake = Math.Min(output.LocoBrake, rollingCap);
                    if (input.LocoWheelSliding)
                        output.LocoBrake = Math.Min(output.LocoBrake, slideCeiling);
                }
                if (needSandBrake)
                    output.LocoBrake = Math.Max(output.LocoBrake, t.SnowSandedIndependent);
                output.SandAmount = BrakingSand(input, output, adhesion, Math.Abs(speed));
                return output;
            }
            notSlowingFor = 0;

            var shortfall = target - speed;
            var brakeOn = input.Tight ? t.TightBrakeOnOverspeed : t.BrakeOnOverspeed;
            var brakeOff = input.Tight ? t.TightBrakeOffOverspeed : t.BrakeOffOverspeed;
            if (snowDescent)
            {
                brakeOn = t.SnowSpeedBand;
                brakeOff = -t.SnowSpeedBand;
            }
            var steepDown = slow && input.Uphill < -t.AirGradeFrom && target > 0.01;
            var gradeFirstSet = steepDown
                ? Math.Min(slowMaxSet, Clamp(t.AirFirstSet + (-input.Uphill - t.AirGradeFrom) * t.AirGradeSetPerSlope, t.AirFirstSet, t.AirGradeFirstMax))
                : slowFirstSet;
            var gradeLeadAcc = steepDown ? Math.Max(acceleration, airSet <= 0 ? -input.Uphill * 9.81 * 0.85 : 0) : 0;
            // Restarting downhill close to a mark, the target falls while the pipe
            // reduction is still travelling. Meet the speed at the end of that delay.
            // Keep the ordinary grade lead on a sustained descent or steady limit.
            var fallingApproach = slow && airSet <= 0 && !input.Tight && !input.Halt
                && input.Uphill < -t.GradeStartFrom && input.HasTargetAhead && input.ToStop > 0
                && input.ToStop < t.AirLetGoFar && speed > t.AirCreepSpeed
                && acceleration > 0.02 && aheadTarget < target - 0.3 && speed >= aheadTarget;
            // The loaded train can gain 3 m/s while air reaches the rear.
            // On a 3% descent full service then slows it only about 0.02 m/s².
            var catchDescent = (input.SteepStop || mixedDescent) && steepDown && input.Uphill <= -0.022
                && speed >= Engineer.StandingSpeed && (airSet <= 0 || acceleration > 0.02);
            // European freight distributors build pressure much sooner.
            // Keep the grade-scaled first application behind an American engine.
            if (catchDescent && !caps.EuropeanCars)
                gradeFirstSet = slowMaxSet;
            var gradeAhead = catchDescent || fallingApproach || (steepDown && (airSet <= 0 || acceleration > 0.02)
                && speed + gradeLeadAcc * t.AirGradeLead >= target);
            if (braking ? -shortfall < brakeOff : -shortfall < brakeOn)
            {
                braking = false;
                independentSaturatedFor = 0;
                wasSliding = false;
                lastSlideLevel = 0;
                if (slideCeiling < 1 && clock >= slideUntil)
                    slideCeiling = Math.Min(1, slideCeiling + t.SlideRecovery * input.Dt);
                Watch(input, speed);
                var clear = t.AirReleaseClear + t.AirRechargeRun * Math.Max(0, speed);
                if (slow && airSet > 0)
                {
                    // The application stays on until the train is well under its target with no
                    // stop near; then it comes off all at once (an American valve can't ease off,
                    // and easing a European one takes most of a minute). Until then, when the
                    // brake is more than the curve wants, power makes up the difference
                    // (stretch braking): the throttle is the fine control the brake can't be.
                    // Never dump a downgrade application just for drifting 1 m/s under the limit:
                    // keep the air set and stretch-brake on steep grades instead of cycling direct-release air.
                    var releaseUnder = steepDown ? Math.Max(t.AirReleaseUnder, 3.0) : t.AirReleaseUnder;
                    var holdingDownhill = steepDown && (acceleration > -0.02 || clock - airSetAt < t.AirStepWait);
                    if (!holdingDownhill && speed < target - releaseUnder && input.ToStop > clear)
                    {
                        airSet = 0;
                        airSetAt = clock;
                    }
                }
                if (gradeAhead && !input.WheelSliding)
                {
                    if (airSet <= 0 && (catchDescent || acceleration > 0.04 || speed >= target - 0.5))
                    {
                        airSet = gradeFirstSet;
                        airSetAt = clock;
                    }
                    else if (airSet > 0 && airSet < slowMaxSet && acceleration > 0.04 && clock - airSetAt > t.AirUrgentWait
                        && (!catchDescent || !caps.EuropeanCars || speed + acceleration * t.AirGradeLead >= target))
                    {
                        airSet = Math.Min(slowMaxSet, airSet + t.AirStep);
                        airSetAt = clock;
                    }
                }
                // The shortfall a moment ahead at this acceleration: a brisk light engine eases
                // off before the target, not after (it overshot by 3 km/h in game, 2026-10-19).
                var ahead = target - (speed + Math.Max(0, acceleration) * t.AccelerationLead);
                // The integral only builds near the target, so it doesn't wind up on the way;
                // but a train well under it and not gaining needs more than the proportional part.
                var stalled = !input.PowerCut && shortfall > 0.2 && acceleration < t.StallAcceleration && (shortfall > t.IntegralBand || Math.Abs(speed) < 0.3);
                if (gradeAhead)
                    integral = 0;
                else if (stalled)
                    integral = Clamp(integral + t.StallRamp * input.Dt, 0, 1);
                else if (!input.PowerCut && Math.Abs(ahead) < t.IntegralBand)
                    integral = Clamp(integral + t.ThrottleIntegral * ahead * input.Dt, 0, Math.Max(t.IntegralLimit, integral));
                // A momentary bail just above the curve takes several seconds
                // to recover. On a steep full-service stop keep the engine set
                // until speed falls below the curve, even at steady speed.
                var retainIndependent = input.SteepStop && input.Uphill <= -0.022 && airSet >= 0.99
                    && !caps.EuropeanCars && overNow >= -t.AirCreepSpeed && speed > t.StandingBelow;
                if (retainIndependent)
                    integral = 0;
                var wanted = gradeAhead || retainIndependent ? 0 : Clamp(t.ThrottleGain * ahead + integral, 0, 1);
                // Power against a set train brake only for a small correction: needing more, the train
                // is over-braked, and the brake comes off rather than fight it (the motors heat).
                // Inside a stop's recharge zone while still at speed (>= 3 m/s, or >= 2.2 m/s on a heavy set,
                // or at any speed on a downgrade), keep the air set and cap stretch power rather than dumping air.
                if (slow && airSet > 0 && wanted > t.AirStretchMax)
                {
                    if ((!input.SteepStop && input.ToStop > clear) || (speed < farLetGoSpeed && input.Uphill >= -t.GradeStartFrom))
                    {
                        airSet = 0;
                        airSetAt = clock;
                    }
                    else
                    {
                        wanted = t.AirStretchMax;
                    }
                }
                // An engine and tender can be more than a third of a short
                // cut. With a settled set on an easing grade, if the cars are
                // already braking and the train is falling well below the curve,
                // bail the engine before trying to pull against its cylinders.
                var bailShortCut = slow && steamAir && caps.ManualLapLocoBrake
                    && !input.SteepStop && !input.Tight && !input.Hold && !input.Halt
                    && !bailLatchedOff && !input.WheelSliding && !input.LocoWheelSliding
                    && input.LocoMassShare > 0 && input.LocoMassShare <= 0.6
                    && airSet > 0.01 && airSet < 0.8 && input.CarBrakesApplied
                    && clock - airSetAt >= build
                    // Farther out, a train already losing speed on a moderate
                    // grade has room to let the engine go before it stalls.
                    && (input.Uphill >= -0.012 || (input.Uphill > -0.015
                        && input.ToStop > Engineer.CoupleRunIn && acceleration < -0.03))
                    && input.ToStop > 20 && input.ToStop <= t.AirLetGoFar
                    && speed >= t.StandingBelow && speed < 2 && shortfall > 0.6 && acceleration < 0.01;
                // At switching speed on level or rising track let a needless
                // reduction go, then coast while the cylinders actually vent.
                // Keep the separate descent and final-stop protections intact.
                if (caps.SlowAir && caps.HasTrainBrake && !input.SteepStop && !downhillAirSet
                    && input.Uphill >= 0 && speed >= 0 && speed < 3 && !input.Halt && !input.PowerCut)
                {
                    if (airSet > 0 && wanted > 0 && shortfall > 0.2 && !gradeAhead)
                    {
                        airSet = 0;
                        airSetAt = clock;
                    }
                    if (input.CarBrakesApplied || airSet > 0)
                        wanted = integral = 0;
                }
                // Let gravity start a short downhill move. Opening the regulator
                // as the independent vents fills the chest just as the first
                // reduction is needed. Allow a small pull if the cut slows or
                // won't roll, without winding up power against a retained set.
                if (steamAir && input.Uphill < -t.AirGradeFrom && speed >= 0
                    && (input.Tight || input.ToStop <= t.AirLetGoFar))
                {
                    downhillCoastFor = acceleration > t.StallAcceleration ? 0 : downhillCoastFor + input.Dt;
                    if (downhillCoastFor < t.AirUrgentWait || shortfall <= 0.2
                        || (speed < t.StandingBelow && input.LocoBrakeCylinderShare > 0.2
                            && airSet <= 0.01 && downhillCoastFor < t.AirStepWait))
                        wanted = integral = 0;
                    else if (input.CarBrakesApplied || airSet > 0 || input.LocoBrakeCylinderShare > 0.2)
                        wanted = integral = Math.Min(wanted, 0.10);
                }
                else
                    downhillCoastFor = 0;
                if (bailShortCut && input.LocoBrakeCylinderShare > 0.1)
                    wanted = integral = 0;
                // After letting go of a steep-downgrade set inside AirLetGoFar of a stop, glide in rather
                // than opening heavy throttle back up while car cylinders release and reservoirs are low.
                var glideSpeed = !caps.GraduatedRelease && !caps.EuropeanCars && input.ToStop <= 75
                    ? t.AirCreepSpeed * 1.5 : 2.2;
                if (slow && downhillAirSet && airSet <= 0 && input.ToStop < t.AirLetGoFar && clock - airSetAt < 30 && speed > glideSpeed)
                    wanted = 0;
                // Notch up gently; shut off at once. While a manual gearbox cuts power to shift,
                // keep the requested throttle steady instead of winding it up without traction.
                var throttleWas = throttle;
                if (input.PowerCut)
                    throttle = Math.Min(wanted, Math.Max(throttleWas, wanted > 0.05 ? 0.1 : 0));
                else
                    throttle = wanted > throttle ? Math.Min(wanted, throttle + t.ThrottleRate * input.Dt) : wanted;
                if (input.Slipping)
                {
                    throttle = slip.Cut(t, throttle, throttleWas, input.SlipLevel, input.GripShare, clock, input.Dt);
                }
                else if (slip.Ceiling < 1)
                {
                    if (adhesion >= t.PoorRailAdhesion && continuousSand && clock >= continuousSandStartedAt + 0.6 && input.GripShare > 0 && input.GripShare < t.GripEaseFrom * 0.85)
                    {
                        // On dry rail, sand has restored grip well below the ease band: clear any stale unsanded slip hold.
                        slip.Until = Math.Min(slip.Until, clock);
                        slip.Ceiling = 1;
                    }
                    else if (clock >= slip.Until)
                    {
                        slip.Ceiling = Math.Min(1, slip.Ceiling + t.SlipRecovery * input.Dt);
                    }
                    throttle = Math.Min(throttle, slip.Ceiling);
                    integral = Math.Min(integral, slip.Ceiling);
                }
                slip.WasSlipping = input.Slipping;
                slip.LastLevel = input.Slipping ? input.SlipLevel : 0;
                // Hot motors: as much as they can take and no more, however far short the train is
                // (by the current for traction motors, below; the throttle here is their backstop).
                var heatCap = HeatThrottleCap(input);
                if (throttle > heatCap)
                {
                    throttle = heatCap;
                    integral = Math.Min(integral, throttle);
                    hotLimited = true;
                }
                // Near the rail's grip (when not already cutting for active slip): no more
                // (including when the next notch would overshoot GripNextMost once moving),
                // and past GripMost, ease back and hold so a notched lever doesn't bounce back.
                // When unsanded and moving slowly on a grade, allow feeling up to SandEaseHold
                // so the unsanded rail carries climbs instead of stalling at GripEaseFrom and
                // demanding continuous sand; while not in forced continuous sand, also hold/ease
                // against unsanded grip when moving so a sand burst doesn't latch throttle high.
                var unsandedGrip = Math.Max(input.GripShare, input.UnsandedGripShare);
                var poorRail = adhesion < t.PoorRailAdhesion;
                var lowSand = input.SandLevel.HasValue && input.SandLevel.Value < t.SandLowShare;
                var unbraked = !input.BrakesDragging && !input.PowerCut && (!slow || airSet <= 0.01) && speed >= -0.2;
                var moving = Math.Abs(speed) >= 0.05;
                var gripNearNow = false;
                if (!input.Slipping)
                {
                    var unsandedNow = unsandedGrip <= input.GripShare * 1.05;
                    var easeLimit = unsandedNow && input.Uphill >= t.GradeStartFrom && shortfall > 0.5 && acceleration < 0.025 ? t.SandEaseHold : t.GripEaseFrom;
                    var nextGripActive = !caps.ContinuousThrottle && input.GripShare > 0
                        && (poorRail ? throttleWas >= 0.08 : throttleWas >= 0.15)
                        && (speed >= 0.25 || input.GripShare > 0.55);
                    var nextGrip = nextGripActive
                        ? input.GripShare * (throttleWas + t.GripStep) / throttleWas
                        : input.GripShare;
                    var nextGripLimit = speed >= 0.25 ? t.GripNextMost : 1.05;
                    var unsandedNextHold = poorRail && !caps.ContinuousThrottle && moving && (!continuousSand || testingUnsanded) && throttleWas >= 0.08 && throttleWas <= 0.25
                        && unsandedGrip > input.GripShare * 1.05
                        && unsandedGrip * (throttleWas + t.GripStep) / throttleWas > t.GripNextMost;
                    var unsandedConserveHold = moving && (!continuousSand || testingUnsanded) && (unsandedGrip > t.SandEaseHold || unsandedNextHold)
                        && (poorRail || lowSand || unsandedGrip > input.GripShare * 1.05);
                    var primingSand = continuousSand && clock < continuousSandStartedAt + 0.6;
                    var gripNear = input.GripShare > easeLimit || nextGrip > nextGripLimit || unsandedConserveHold || primingSand;
                    gripNearNow = gripNear;
                    if (gripNear && throttle > throttleWas)
                        throttle = throttleWas;
                    // Back only toward what the rail will take, never all the way off: shut off, a train
                    // on a wet grade rolls back and starts again, and again (in game, 2026-11-19).
                    if (input.GripShare > t.GripMost)
                    {
                        var backed = t.EaseGrip(throttleWas, throttle, input.GripShare, t.GripEaseFrom, input.Dt);
                        throttle = Math.Min(throttle, backed);
                        slip.Ceiling = Math.Min(slip.Ceiling, throttle);
                        if (slip.Until < clock + t.GripHold)
                            slip.Until = clock + t.GripHold;
                    }
                    // Ease throttle back into unsanded grip BEFORE shutting off continuous sand,
                    // or when moving well enough and accelerating above what the unsanded rail holds.
                    else if (testingUnsanded && unsandedGrip > t.SandEaseHold)
                    {
                        var backed = Math.Max(throttleWas * (t.SandEaseHold * 0.96) / unsandedGrip, Math.Min(throttle, throttleWas) - t.GripCut * 1.5 * input.Dt);
                        throttle = Math.Min(throttle, backed);
                    }
                    else if (moving && !continuousSand && unsandedGrip > t.SandEaseMost && acceleration >= 0.005
                        && !(!poorRail && input.Uphill >= t.GradeStartFrom && speed < 1.0)
                        && (poorRail || lowSand || unsandedGrip > input.GripShare * 1.05))
                    {
                        var backed = t.EaseGrip(throttleWas, throttle, unsandedGrip, t.SandEaseHold, input.Dt);
                        throttle = Math.Min(throttle, backed);
                    }
                    if (gripNear || testingUnsanded)
                        integral = Math.Min(integral, throttle);
                }
                // Near the generator's limit (lower as the motors heat): no more, and over it, less.
                var ampsEase = AmpsEase(input);
                if (input.AmpsShare > ampsEase && throttle > throttleWas)
                {
                    throttle = throttleWas;
                    if (ampsEase < t.AmpsEaseFrom)
                        hotLimited = true;
                }
                if (input.AmpsShare > AmpsMost(input))
                {
                    throttle = Math.Max(0, Math.Min(throttle, throttleWas) - t.SlipCut * input.Dt);
                    if (ampsEase < t.AmpsEaseFrom)
                        hotLimited = true;
                }
                if (input.AmpsShare > ampsEase)
                    integral = Math.Min(integral, throttle);
                if (clock < slip.Until)
                    integral = Math.Min(integral, throttle);
                var sandOn = poorRail ? t.SandPoorRailGripOn : t.SandGripOn;
                var unsandedNext = poorRail && throttle >= t.GripStep && unsandedGrip > 0 && wanted > throttle + 0.01
                    ? unsandedGrip * (throttle + t.GripStep) / throttle
                    : unsandedGrip;
                // Continuous sand is reserved for trains that genuinely cannot move or are bogging down
                // toward a stall on unsanded rail (never re-triggering just because a fast train settles
                // toward its natural unsanded climb speed).
                var drySlipHeld = !poorRail && (clock < slip.Until || (slip.Ceiling < 0.99 && throttle >= slip.Ceiling - 0.01))
                    && (moving || throttle <= 0.20);
                var gripHeldBack = gripNearNow || unsandedGrip >= (moving || poorRail ? t.GripEaseFrom : t.SandEaseHold)
                    || (clock < slip.Until && poorRail) || drySlipHeld;
                var rollingBackUphill = speed < -0.05 && input.Uphill >= t.GradeStartFrom && unsandedGrip >= 0.50;
                var stallAccelCap = speed >= 0.5 ? -0.001 : 0.005;
                var lowEnoughToStall = speed < 2.5;
                if (unbraked && throttle > 0.01 && shortfall > 0.5 && lowEnoughToStall && acceleration < stallAccelCap && gripHeldBack)
                    gripStallFor += input.Dt;
                else if (!unbraked || throttle <= 0.01 || !lowEnoughToStall || (acceleration >= 0.02 && !drySlipHeld) || (!gripNearNow && !drySlipHeld && unsandedGrip < t.GripEaseFrom * 0.9))
                    gripStallFor = 0;
                var stallWait = moving ? t.ContinuousSandWait : t.StandStallSandWait;
                if (!unbraked || throttle <= 0.01)
                {
                    continuousSand = false;
                    testingUnsanded = false;
                }
                else if (!continuousSand && (rollingBackUphill || gripStallFor >= stallWait))
                {
                    continuousSand = true;
                    testingUnsanded = false;
                    continuousSandStartedAt = clock;
                    var baseTest = !poorRail ? 4.0 : lowSand ? 6.0 : t.ContinuousSandTestEvery;
                    var baseSpeed = !poorRail ? 1.0 : lowSand ? 1.2 : 2.25;
                    if (clock - continuousSandEndedAt < 18.0)
                    {
                        // Previous unsanded test couldn't hold (e.g. a notched diesel in its low-speed gap):
                        // climb higher before testing unsanded again instead of oscillating at the same speed.
                        continuousSandTestWait = Math.Min(16.0, Math.Max(baseTest, continuousSandTestWait + 4.0));
                        continuousSandTestSpeed = Math.Min(5.0, Math.Max(baseSpeed, Math.Max(continuousSandTestSpeed, speed) + 1.5));
                    }
                    else
                    {
                        continuousSandTestWait = baseTest;
                        continuousSandTestSpeed = baseSpeed;
                    }
                    continuousSandNextTest = clock + continuousSandTestWait;
                }
                else if (continuousSand)
                {
                    var testSpeed = lowSand ? Math.Min(continuousSandTestSpeed, 2.5) : continuousSandTestSpeed;
                    var safeUnsandedMoving = !poorRail && unsandedGrip > 0 && unsandedGrip <= t.GripEaseFrom
                        && speed >= 0.8 && clock >= continuousSandStartedAt + 4.0 && acceleration >= -0.005;
                    if (unsandedGrip > 0 && unsandedGrip <= t.SandEaseHold)
                    {
                        if (testingUnsanded || safeUnsandedMoving || (speed >= testSpeed && clock >= continuousSandNextTest))
                        {
                            continuousSand = false;
                            testingUnsanded = false;
                            continuousSandEndedAt = clock;
                            gripStallFor = 0;
                            sandCooldownUntil = Math.Max(sandCooldownUntil, clock + t.SandCooldown);
                        }
                    }
                    else if (!testingUnsanded && speed >= testSpeed && clock >= continuousSandNextTest && acceleration >= 0.01)
                    {
                        // Ease throttle back into unsanded grip first, then stop sanding and test if wheels hold.
                        testingUnsanded = true;
                    }
                }
                // Short non-latching proactive burst with a floor time between bursts (suppressed when low on sand).
                if (!unbraked || throttle <= 0.01 || lowSand)
                    sandBurstUntil = double.NegativeInfinity;
                else if (moving && !continuousSand && clock >= sandCooldownUntil
                    && (unsandedGrip >= sandOn || (poorRail && unsandedNext >= 0.98 && acceleration < 0.005)))
                {
                    sandBurstUntil = clock + t.SandBurst;
                    sandCooldownUntil = sandBurstUntil + t.SandCooldown;
                }
                if (speed >= t.GradeStartSandBelow)
                    gradeSandUntil = double.NegativeInfinity;
                var burstActive = !lowSand && clock < sandBurstUntil && moving;
                var gradeStartActive = !lowSand && clock < gradeSandUntil && speed < t.GradeStartSandBelow
                    && (moving || GuardedStart || (slow && poorRail && !caps.ContinuousThrottle && input.Uphill >= t.GradeStartFrom));
                var postSlipActive = clock < slip.SandUntil && (moving || poorRail) && (throttle > 0.01 || wanted > 0.05);
                var fallbackUphillSand = !lowSand && unsandedGrip <= 0 && moving
                    && input.Uphill >= t.SandUphillFrom && speed < t.SandUphillBelow && throttle >= t.SandUphillThrottle;
                output.Sand = input.Slipping
                    || (unbraked && (
                        postSlipActive
                        || (throttle > 0.01 && (
                            continuousSand
                            || burstActive
                            || gradeStartActive
                            || fallbackUphillSand))));
                // Only a preventive burst can use less than full flow. Keep recovery,
                // grade starts and sustained pulls at the existing setting.
                if (output.Sand && burstActive && !input.Slipping && !postSlipActive
                    && !continuousSand && !gradeStartActive && !fallbackUphillSand)
                    output.SandAmount = SandControl.PreventiveBurst(adhesion, unsandedGrip);
                if (!Resting)
                    holdHard = false;
                // A train that won't move under power: rest the motors rather than burn them.
                // Not moving forward under power: standing, or rolling back down the grade;
                // or its wheels only spinning.
                if (!input.PowerCut && speed < 0.1 && (throttle >= t.StallThrottle || clock < slip.Until))
                {
                    stalledFor += input.Dt;
                    if (stalledFor > t.StallLimit)
                    {
                        stalledFor = 0;
                        Stalls++;
                        restUntil = clock + t.StallRest;
                        hotClimb = false;
                    }
                }
                else if (speed > 0.3)
                {
                    stalledFor = 0;
                    Stalls = 0;
                }
                if (Resting)
                {
                    // Resting on a grade, held on the brakes: on the loco brake alone a heavy train rolls back.
                    throttle = 0;
                    integral = 0;
                    continuousSand = false;
                    testingUnsanded = false;
                    gripStallFor = 0;
                    sandBurstUntil = double.NegativeInfinity;
                    output.Throttle = 0;
                    output.Sand = false;
                    output.LocoBrake = 1;
                    if (Math.Abs(speed) > t.HoldCreep)
                        holdHard = true;
                    output.TrainBrake = !caps.HasTrainBrake ? 0 : slow ? Math.Max(airSet, holdHard ? 1 : 0) : holdHard ? 1 : t.HoldTrainBrake;
                    if (slow && output.TrainBrake > airSet)
                    {
                        airSet = output.TrainBrake;
                        airSetAt = clock;
                    }
                    return output;
                }
                output.Throttle = throttle;
                if (slow)
                {
                    output.TrainBrake = airSet;
                    if (airSet <= 0.01)
                        bailLatchedOff = false;
                    // Keep the independent set while the first reduction travels.
                    // Bailing immediately on a loaded descent gains speed that
                    // even full service cannot shed in the remaining distance.
                    // After a release on a dip the cars may still be venting
                    // as a second set starts. Bring in the engine as soon as
                    // speed is rising into the falling target.
                    if (catchDip && throttle <= 0)
                        output.LocoBrake = 1;
                    else if (mixedDescent && airSet > 0 && overNow > 0.1 && throttle <= 0
                        && !input.WheelSliding && !input.LocoWheelSliding)
                        output.LocoBrake = Math.Min(1, 0.25 + overNow);
                    // Even below the normal brake-on margin, bailing the engine
                    // while already above the steep curve costs longitudinal grip.
                    else if ((catchDescent || retainIndependent || (input.SteepStop && input.Uphill <= -0.022 && overNow > 0.1))
                        && airSet >= 0.99 && !input.WheelSliding && !input.LocoWheelSliding && throttle <= 0)
                        output.LocoBrake = 1;
                    else if (airSet > 0.01 && !bailLatchedOff && !input.Hold && !input.Tight && input.ToStop > 0
                        && Math.Abs(speed) >= t.StandingBelow && (input.LocoMassShare <= t.BailMaxLocoMassShare || bailShortCut))
                        output.BailOff = true;
                }
                // Rolling back against the way it should go: hold it on the loco brake until power takes it.
                if (speed < -0.2)
                {
                    output.LocoBrake = 1;
                    output.BailOff = false;
                }
                return output;
            }

            braking = true;
            continuousSand = false;
            testingUnsanded = false;
            gripStallFor = 0;
            sandBurstUntil = double.NegativeInfinity;
            throttle = 0;
            integral = 0;
            var brake = Clamp(t.BrakeBase + t.BrakeGain * (-shortfall - brakeOff), 0, 1);
            if (snowDescent && !urgent)
            {
                // Counter gravity before adding the speed correction. Waiting
                // for overspeed alone leaves little room to stop on a grade.
                brake = Math.Min(snowLimit, snowHolding - t.SnowBrakeGain * shortfall);
            }
            // Finishing a stop to 0 km/h (Road 0 / Halt): don't let proportional braking taper
            // so low that a fluid-coupler loco's idle creep balances it above HoldStopped.
            if (target <= 0.01 && speed < 2.0)
                brake = Math.Max(brake, t.FinalTrainBrakeWithCars);
            UpdateSlideLimit(input, brake, adhesion, Math.Abs(speed));
            var brakeCap = Math.Abs(speed) >= t.StandingBelow
                ? RollingBrakeCap(input, adhesion, adhesionBrakeCap, urgent, brake)
                : 1.0;
            brake = Math.Min(brake, brakeCap);
            if (caps.HasDynamicBrake)
                output.DynamicBrake = Math.Min(Clamp(brake * 1.5, 0, 1), brakeCap);
            if (slow)
                ApplySlowAir(ref output, input, caps, brake, shortfall, gradeFirstSet, slowMaxSet);
            else
                ApplyStockOrIndependent(ref output, input, caps, brake, brakeCap, shortfall, target,
                    finalDecel, slowFirstSet, slowMaxSet, needSandBrake);
            if (catchDip)
            {
                output.LocoBrake = 1;
                output.BailOff = false;
            }
            if (input.LocoWheelSliding && Math.Abs(speed) >= t.StandingBelow)
            {
                output.LocoBrake = Math.Min(output.LocoBrake, slideCeiling);
                output.DynamicBrake = Math.Min(output.DynamicBrake, slideCeiling);
            }
            output.SandAmount = BrakingSand(input, output, adhesion, Math.Abs(speed));
            return output;
        }

        private void ApplySlowAir(ref ControlOutput output, ControlInput input, ControlCapabilities caps,
            double brake, double shortfall, double gradeFirstSet, double slowMaxSet)
        {
            var t = Tuning;
            var speed = input.Speed;
            // The loco and dynamic brakes follow the overspeed; the train brake is set,
            // then stepped up while the train still isn't slowing enough, never eased,
            // and never stepped up while wheels are sliding.
            var over = -shortfall;
            if (!input.WheelSliding)
            {
                if (airSet <= 0)
                {
                    if (over > (input.Tight ? t.TightAirApplyOverspeed : caps.HasTrainBrake ? t.AirApplyOverspeedWithCars : t.AirApplyOverspeed))
                    {
                        airSet = gradeFirstSet;
                        airSetAt = clock;
                    }
                }
                else
                {
                    // Not slowing as fast as it must (the target's fall, and the overspeed closed
                    // over a while), once the last step has had time to show: more air.
                    var needed = Math.Max(0, -targetRate) + over / t.AirCloseOver;
                    var slowing = -acceleration;
                    var steepGaining = input.Uphill < -t.GradeStartFrom && acceleration > 0.02 && over > t.AirStepOverspeed;
                    var due = clock - airSetAt > t.AirStepWait
                        || (((over > t.AirUrgentOverspeed && overRate > 0) || steepGaining) && clock - airSetAt > t.AirUrgentWait);
                    if (due && over > t.AirStepOverspeed && slowing < needed && airSet < slowMaxSet)
                    {
                        airSet = Math.Min(slowMaxSet, airSet + t.AirStep);
                        airSetAt = clock;
                    }
                }
            }
            output.TrainBrake = airSet;
            var farBehind = speed - input.Target > t.BailBehindCurve;
            var gainingMargin = airSet >= 0.99 ? 0.3 : 1.0;
            var gainingOver = input.Uphill < -t.GradeStartFrom && speed - input.Target > gainingMargin && acceleration > 0.02 && airSet >= t.AirFirstSet;
            var urgentLocoHelp = farBehind || gainingOver;
            if (airSet > 0.01 && gainingOver)
                bailLatchedOff = true;
            var bailService = airSet > 0.01 && !bailLatchedOff && !urgentLocoHelp && !input.Tight && input.ToStop > 0 && !input.Hold
                && Math.Abs(speed) >= t.StandingBelow && input.LocoMassShare <= t.BailMaxLocoMassShare;
            output.BailOff = bailService;
            // Full service barely balances a loaded train on steep track.
            // Keep the engine at full pressure while behind the stop curve.
            var behindSteepStop = input.SteepStop && airSet >= 0.99 && over > 0.1
                && input.Uphill <= -0.022 && !input.LocoWheelSliding && !input.WheelSliding;
            if (behindSteepStop)
            {
                output.BailOff = false;
                output.LocoBrake = 1;
                return;
            }
            var fullAirGaining = airSet >= 0.99 && (gainingOver || (bailLatchedOff && acceleration > 0.01 && over > 0.5));
            output.LocoBrake = bailService ? 0
                : fullAirGaining ? 1
                : (urgentLocoHelp || bailLatchedOff) ? brake
                : (caps.HasTrainBrake ? Math.Min(brake, t.LocoBrakeWithCars) : brake);
        }

        private void ApplyStockOrIndependent(ref ControlOutput output, ControlInput input, ControlCapabilities caps,
            double brake, double brakeCap, double shortfall, double target, double finalDecel,
            double slowFirstSet, double slowMaxSet, bool needSandBrake)
        {
            var t = Tuning;
            var speed = input.Speed;
            if (caps.HasTrainBrake && !caps.PreferIndependent)
            {
                // Dynamic braking takes a few seconds to build. On a steep descent
                // give the cars their share immediately while it comes in.
                var blend = Clamp((-input.Uphill - t.AirGradeFrom) / 0.012, 0, 1);
                var assisted = Clamp((brake - 0.3) * 1.4, 0, 1);
                output.TrainBrake = caps.HasDynamicBrake && target > 0.01
                    ? Math.Min(assisted + blend * (brake - assisted), brakeCap) : brake;
            }
            else
            {
                output.LocoBrake = brake;
                output.TrainBrake = airSet;
                // Safety fallback:
                // - Short cut with cars behind (PreferIndependent && HasTrainBrake): engage automatic if full independent can't hold the curve.
                // - Light engine (!HasTrainBrake && HasBackupTrainBrake): automatic is strictly a last-resort backup if independent fails to decelerate at all.
                var cylReady = !caps.ManualLapLocoBrake || input.LocoBrakeCylinderShare < 0 || input.LocoBrakeCylinderShare >= 0.85;
                var satWait = caps.ManualLapLocoBrake && input.LocoBrakeCylinderShare < 0 ? t.ManualLapBackupWait : t.IndependentBackupWait;
                if (caps.PreferIndependent && caps.HasTrainBrake && brake >= brakeCap - 0.01 && cylReady && !input.WheelSliding)
                {
                    independentSaturatedFor += input.Dt;
                    var neededDecel = !double.IsPositiveInfinity(input.ToStop) && speed > 0
                        ? speed * speed / (2 * Math.Max(2.0, input.ToStop - t.FinalStopDistance))
                        : 0;
                    var curveShort = -shortfall > 1.5 && -acceleration < Math.Max(finalDecel * 0.75, neededDecel);
                    var stopShort = !double.IsPositiveInfinity(input.ToStop) && input.ToStop < 120 && -acceleration < neededDecel;
                    if (independentSaturatedFor >= satWait && speed > 1.2 && (curveShort || stopShort))
                    {
                        airSet = Math.Max(airSet, -shortfall > 2.5 ? slowMaxSet : slowFirstSet);
                        airSetAt = clock;
                        output.TrainBrake = airSet;
                    }
                }
                else if (!caps.HasTrainBrake && caps.HasBackupTrainBrake && brake >= 0.99 && cylReady && !input.WheelSliding && brakeCap >= 0.99)
                {
                    independentSaturatedFor += input.Dt;
                    var brakeFailed = independentSaturatedFor >= satWait && speed > 2.0 && -acceleration < 0.10;
                    var emergencyPast = input.ToStop <= -5.0 && speed > 2.0;
                    if (brakeFailed || emergencyPast)
                    {
                        airSet = 1;
                        airSetAt = clock;
                        output.TrainBrake = airSet;
                    }
                }
                else
                {
                    independentSaturatedFor = 0;
                }
            }
            // On a steep enough drift the cars cannot hold the speed alone.
            // Use the extra grip at the sanded locomotive while it is rolling.
            if (needSandBrake && speed > target)
                output.LocoBrake = Math.Max(output.LocoBrake, t.SnowSandedIndependent);
        }

        private void UpdateSlideLimit(ControlInput input, double currentBrake, double adhesion, double absSpeed)
        {
            var t = Tuning;
            if (absSpeed < t.StandingBelow)
            {
                wasSliding = false;
                lastSlideLevel = 0;
                return;
            }
            if (input.WheelSliding)
            {
                // A slide beginning on rail below dry: the rest of this application stays under
                // the train brake that started it.
                if (!wasSliding && adhesion < SnowAdhesion && lastTrainBrake > 0)
                {
                    probeTop = Math.Min(probeTop, Math.Max(t.SlideFloor, lastTrainBrake - t.BrakeProbeBackoff));
                    slideLevel = Math.Min(slideLevel, lastTrainBrake);
                }
                var unlocking = wasSliding && input.WheelSlideLevel > 0 && lastSlideLevel > 0
                    && input.WheelSlideLevel < lastSlideLevel * 0.80;
                if (!unlocking)
                {
                    var cut = t.SlideCut * input.Dt + (wasSliding ? 0 : t.SlideInitialCut);
                    slideCeiling = Math.Max(t.SlideFloor, Math.Min(slideCeiling, currentBrake) - cut);
                }
                slideUntil = clock + t.SlideHold;
                var slideSandFor = adhesion < t.BrakeSandAdhesion ? t.BrakeSandFor : t.SandFor;
                brakeSandUntil = Math.Max(brakeSandUntil, clock + slideSandFor);
            }
            else if (slideCeiling < 1 && clock >= slideUntil)
            {
                slideCeiling = Math.Min(1, slideCeiling + t.SlideRecovery * input.Dt);
            }
            wasSliding = input.WheelSliding;
            lastSlideLevel = input.WheelSliding ? input.WheelSlideLevel : 0;
        }

        private float BrakingSand(ControlInput input, ControlOutput output, double adhesion, double absSpeed)
        {
            var t = Tuning;
            if (absSpeed < t.StandingBelow)
                return 0f;
            if (input.WheelSliding || clock < brakeSandUntil)
                return 1f;
            var urgent = input.ToStop <= 0 || input.Speed - input.Target > 2.5;
            if (!urgent && input.SandLevel.HasValue && input.SandLevel.Value < t.SandLowShare)
                return 0f;
            if (adhesion >= t.BrakeSandAdhesion
                || !(output.LocoBrake > 0.20 || output.DynamicBrake > 0.20 || output.TrainBrake > 0.30))
                return 0f;
            if (urgent || adhesion < SnowAdhesion || input.LocoWheelSliding || input.Slipping)
                return 1f;
            var demand = Math.Max(output.TrainBrake, Math.Max(output.LocoBrake, output.DynamicBrake));
            // A light brake gets a quarter opening, rising to full at 70% brake.
            return (float)Clamp(0.25 + 1.5 * (demand - 0.20), 0.25, 1);
        }

        private enum GradeStart
        {
            None,
            Against,
            Releasing,
        }

        private GradeStart gradeStart;
        private bool holdHard;
        private readonly SteamChest chest = new SteamChest();
        private double startChest = double.NaN;
        private double startRegulator;
        private double railShortFor;
        private double cutoffTrim;
        private double trimUntil = double.NegativeInfinity;

        /// <summary>The steam chest as the controller last read it.</summary>
        public SteamChest Chest => chest;
        private double releaseProbeFor;
        private double gradeSandUntil = double.NegativeInfinity;

        /// <summary>
        /// A start uphill with the brakes still on: power up against them
        /// (train brake as set, loco brake full), then the train brake off
        /// with the loco brake and the power holding. Sand stays off while
        /// standing on locked brakes and only primes on release if the start
        /// is slipping, on poor rail, or right at the grip limit.
        /// </summary>
        private ControlOutput TakeUpPower(ControlInput input, bool slow, bool continuousThrottle)
        {
            var t = Tuning;
            Watch(input, input.Speed);
            var want = Math.Min(t.GradeStartMost, t.GradeStartPower + t.GradeStartPerGrade * input.Uphill);
            var heatCap = HeatThrottleCap(input);
            if (want > heatCap)
            {
                want = heatCap;
                hotLimited = true;
            }
            if (gradeStart == GradeStart.None)
            {
                gradeStart = GradeStart.Against;
                releaseProbeFor = 0;
                startChest = double.NaN;
                startRegulator = 0;
                railShortFor = 0;
            }
            if (input.PowerCut)
            {
                // Keep both brakes firmly applied until the manual gearbox has engaged and restored traction.
                // Signal small throttle demand so a neutral gearbox knows to engage 1st gear; no sand while standing unpowered.
                TakingUpPower = true;
                return new ControlOutput { Throttle = Math.Max(throttle, 0.1), LocoBrake = 1, TrainBrake = slow ? airSet : holdHard ? 1 : t.HoldTrainBrake, Sand = false };
            }
            // Against locked wheels the current climbs fast: taken up as far as the generator and rail grip allow
            // (including next-notch projection on notched locos on poor rail so snow starts don't jump straight into wheel slip).
            var poorRail = (input.RailAdhesion > 0 ? Clamp(input.RailAdhesion, 0.2, 1.0) : 1.0) < t.PoorRailAdhesion;
            var nextTakeUpGrip = !continuousThrottle && poorRail && throttle >= 0.08 && throttle <= 0.20 && input.GripShare > 0.55
                ? input.GripShare * (throttle + t.GripStep) / throttle
                : input.GripShare;
            // Steam: standing, any regulator at all fills the chest to the boiler's pressure, and the
            // chest is what pulls. Find first whether the rail can hold the train here at all; then take
            // up the chest to what the grade needs and shut the regulator there (the chest holds what
            // it has), and only then let the brakes off.
            // The chest aimed at is kept through the release: standing, a regulator opened again
            // would fill the chest to the boiler's pressure all the same.
            if (chest.Known && gradeStart == GradeStart.Against)
            {
                startChest = SteamStartChest(input, out var railHolds);
                railShortFor = railHolds ? 0 : railShortFor + input.Dt;
                if (!railHolds)
                {
                    throttle = 0;
                    integral = 0;
                    if (railShortFor >= t.RailShortFor && CantMove == CantMove.No)
                        CantMove = CantMove.RailWontHold;
                    TakingUpPower = true;
                    return new ControlOutput { LocoBrake = 1, TrainBrake = slow ? airSet : holdHard ? 1 : t.HoldTrainBrake, Sand = false };
                }
            }
            else if (!chest.Known)
                startChest = double.NaN;
            var steamChest = startChest;
            var chestTakenUp = !double.IsNaN(steamChest) && chest.WillReach(steamChest, t.ChestLead);
            if (chestTakenUp)
                startRegulator = Math.Max(startRegulator, throttle);
            if (input.AmpsShare > AmpsMost(input) || input.Slipping)
                throttle = Math.Max(0, throttle - t.SlipCut * input.Dt);
            else if (chestTakenUp)
                throttle = 0;
            else if (input.AmpsShare <= AmpsEase(input) && input.GripShare <= t.GripTakeUp && nextTakeUpGrip <= 1.05 && input.Speed < 0.05)
                throttle = Math.Min(want, throttle + t.ThrottleRate * input.Dt);
            integral = throttle;
            // Once power is up, current/grip is at its take-up limit, or the train is already pulling
            // forward uphill against the brakes, release the train brake so the line can charge.
            // A steam loco whose pull per bar is learned goes on its chest instead of its regulator.
            var poweredUp = chest.Known && !double.IsNaN(steamChest) ? chest.Pressure >= t.ChestReached * steamChest : throttle >= want - 1e-9;
            if (gradeStart == GradeStart.Against && (poweredUp || input.AmpsShare > AmpsEase(input) || input.GripShare > t.GripTakeUp || nextTakeUpGrip > 1.05 || input.Speed >= 0.05))
                gradeStart = GradeStart.Releasing;
            if (gradeStart == GradeStart.Against)
            {
                TakingUpPower = true;
                return new ControlOutput { Throttle = throttle, LocoBrake = 1, TrainBrake = slow ? airSet : holdHard ? 1 : t.HoldTrainBrake, Sand = input.Slipping };
            }
            airSet = 0;
            // Do not sand while standing on the loco brake unless actually slipping.
            return new ControlOutput { Throttle = throttle, LocoBrake = 1, Sand = input.Slipping };
        }

        private ControlOutput HoldStopped(ControlCapabilities caps, double speed, double grade)
        {
            throttle = 0;
            integral = 0;
            braking = true;
            continuousSand = false;
            testingUnsanded = false;
            gripStallFor = 0;
            sandBurstUntil = double.NegativeInfinity;
            return Held(caps, speed: speed, grade: grade);
        }

        /// <summary>
        /// Estimated slow-air propagation/build wait, s, scaled by consist length
        /// (base valve/lead fill plus ~0.35 s per car; defaults to 10 cars when unknown).
        /// </summary>
        public static double AirBuildWait(int carCount) =>
            Clamp(2.0 + 0.35 * (carCount > 0 ? carCount : 10), 2.0, 12.0);

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>Whether the engineer can move its train, and if not, what held it back.</summary>
    public enum CantMove
    {
        No,
        /// <summary>The wheels slipped, or the pull stood at the rail's grip.</summary>
        Grip,
        /// <summary>The loco's power: the throttle open, the current or the motors' heat at their limit, or resting after a stall.</summary>
        Power,
        /// <summary>Neither: something else holds it (a hand brake, a brake that won't come off).</summary>
        Unknown,
        /// <summary>Crept past the air-wait hold limit on a grade with every hand brake set while trying to charge.</summary>
        HoldCharge,
        /// <summary>Even full braking and rolling resistance cannot balance the descent.</summary>
        InsufficientBrakes,
        /// <summary>A grade start not tried: holding the train on the grade would take more than the rail's grip (#251).</summary>
        RailWontHold,
    }
}
