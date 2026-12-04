using System;

namespace AIEngineer.Core.Driving
{
    /// <summary>Why a helper's power is currently shut off or capped (for status display).</summary>
    public enum HelperLimit : byte
    {
        None,
        LeadOpposing,
        LeadNeutral,
        LeadBraking,
        EngineOff,
        FuseOff,
        GearboxFault,
        HotMotors,
        AmpsLimit,
        WheelSlip,
        RailGrip,
        TopSpeed,
    }

    /// <summary>One tick's inputs for <see cref="HelperController"/>: the lead's levers and the helper's own state.</summary>
    public struct HelperInput
    {
        /// <summary>Seconds since the last tick.</summary>
        public double Dt;

        /// <summary>Whether the helper has been signalled to work (true after two long / three short, false while waiting or after one short).</summary>
        public bool Working;

        /// <summary>The direction the helper was signalled to work, relative to the lead (true = lead's forward).</summary>
        public bool WantAhead;

        /// <summary>Whether the helper faces the same way as the lead.</summary>
        public bool SameWay;

        /// <summary>Whether the train is standing (|speed| &lt; <see cref="Engineer.StandingSpeed"/>).</summary>
        public bool Standing;

        /// <summary>The helper loco's own forward speed, m/s (positive toward its front).</summary>
        public double LocoForwardSpeed;

        public bool HelperIsSteam;
        public bool LeadIsSteam;

        /// <summary>Lead throttle / regulator, 0 to 1.</summary>
        public double LeadThrottle;

        /// <summary>Lead reverser, 0 back, 0.5 neutral, 1 forward.</summary>
        public double LeadReverser;

        /// <summary>Lead dynamic / hydrodynamic brake, 0 to 1 (0 if none).</summary>
        public double LeadDynamicBrake;

        /// <summary>Helper's current reverser position, 0 to 1.</summary>
        public double CurrentReverser;

        /// <summary>Whether the helper's prime mover is running (or steam with player firing).</summary>
        public bool EngineRunning;

        /// <summary>Whether a traction motor power fuse is off on the helper or its MU group.</summary>
        public bool FuseOff;

        /// <summary>Whether the helper's manual gearbox has faulted.</summary>
        public bool GearboxFaulted;

        /// <summary>Whether the helper's manual gearbox is currently cutting power to shift or engage.</summary>
        public bool PowerCut;

        /// <summary>Drivetrain top safe speed in m/s (0 = no cap).</summary>
        public double DrivetrainMaxSpeed;

        /// <summary>Worst motor or normalized transmission/engine temperature on the helper (or its MU group), °C.</summary>
        public double MotorHeat;

        /// <summary>Worst traction generator current as a share of its limit on the helper (or its MU group); 0 when unknown.</summary>
        public double AmpsShare;

        /// <summary>Whether driven wheels on the helper (or its MU group) are slipping — never the lead's.</summary>
        public bool Slipping;

        /// <summary>Worst wheelslip severity (0..1) on the helper (or its MU group).</summary>
        public double SlipLevel;

        /// <summary>Worst driving force as a share of rail grip on the helper (or its MU group); 0 when unknown.</summary>
        public double GripShare;

        /// <summary>Same driving force as a share of unsanded rail grip (0 when unknown).</summary>
        public double UnsandedGripShare;

        /// <summary>Effective rail adhesion factor (0.2..1.0; 0 treated as 1.0 dry).</summary>
        public double RailAdhesion;

        /// <summary>Sandbox fill share (0..1) on the helper (or its MU group); null when unknown.</summary>
        public double? SandLevel;
    }

    /// <summary>One tick's control output for a helper locomotive.</summary>
    public struct HelperOutput
    {
        public double Throttle;
        public double LocoBrake;
        public bool Sand;

        /// <summary>Desired helper direction (true = helper's front, false = back); null leaves the reverser alone.</summary>
        public bool? Forward;

        /// <summary>Explicit steam reverser position (0..1) when <see cref="HelperInput.HelperIsSteam"/> is true; null otherwise.</summary>
        public double? SteamReverser;

        public HelperLimit Limit;
    }

    public sealed class HelperController
    {
        /// <summary>Lead dynamic/hydraulic brake above this shuts the helper off.</summary>
        public const double LeadBrakeShutoff = 0.05;

        /// <summary>Lead reverser travel from center (0..1) below this counts as neutral / mid-gear.</summary>
        public const double NeutralBand = 0.10;

        /// <summary>Maximum rate a non-steam helper opens its throttle, per second (closing is immediate).</summary>
        public const double DieselThrottleRate = 0.15;

        private readonly ControlTuning tuning;
        private double clock;
        private double throttle;
        private double slipCeiling = 1;
        private double slipHold;
        private double sandFor;
        private double lastSlipLevel;
        private bool wasSlipping;
        private double sandBurstUntil = double.NegativeInfinity;
        private double sandCooldownUntil = double.NegativeInfinity;
        private double slipUntil = double.NegativeInfinity;
        private double sandUntil = double.NegativeInfinity;

        public HelperController(ControlTuning tuning = null)
        {
            this.tuning = tuning ?? new ControlTuning();
        }

        public void Reset()
        {
            throttle = 0;
            slipCeiling = 1;
            slipHold = 0;
            sandFor = 0;
            lastSlipLevel = 0;
            wasSlipping = false;
            sandBurstUntil = double.NegativeInfinity;
            sandCooldownUntil = double.NegativeInfinity;
            slipUntil = double.NegativeInfinity;
            sandUntil = double.NegativeInfinity;
        }

        public HelperOutput Tick(HelperInput input)
        {
            var dt = Math.Max(0, input.Dt);
            clock += dt;
            var t = tuning;

            if (!input.Working)
            {
                throttle = 0;
                sandBurstUntil = double.NegativeInfinity;
                wasSlipping = false;
                lastSlipLevel = 0;
                double? idleSteamRev = null;
                if (input.HelperIsSteam && Math.Abs(input.LocoForwardSpeed) >= SteamGear.MovingSpeed)
                    idleSteamRev = input.LocoForwardSpeed > 0 ? 1.0 : 0.0;
                return new HelperOutput
                {
                    Throttle = 0,
                    LocoBrake = input.Standing ? 1.0 : 0.5,
                    Sand = false,
                    Forward = null,
                    SteamReverser = idleSteamRev,
                    Limit = HelperLimit.None,
                };
            }

            var ownForward = input.WantAhead == input.SameWay;
            var leadAhead = input.LeadReverser > 0.5;
            var leadCutoff = Clamp(Math.Abs(input.LeadReverser - 0.5) * 2.0, 0, 1);
            var leadNeutral = leadCutoff < NeutralBand;
            // Steam-behind-steam keeps its existing rule (mid-gear still matches wantAhead while
            // flooring cutoff); non-steam leads/helpers treat neutral/mid-gear as no traction.
            var leadAgrees = input.HelperIsSteam && input.LeadIsSteam
                ? (leadNeutral || leadAhead == input.WantAhead)
                : (!leadNeutral && leadAhead == input.WantAhead);

            var limit = HelperLimit.None;
            double wanted;
            if (input.FuseOff)
            {
                wanted = 0;
                limit = HelperLimit.FuseOff;
            }
            else if (input.GearboxFaulted)
            {
                wanted = 0;
                limit = HelperLimit.GearboxFault;
            }
            else if (!input.EngineRunning)
            {
                wanted = 0;
                limit = HelperLimit.EngineOff;
            }
            else if (input.LeadDynamicBrake > LeadBrakeShutoff)
            {
                wanted = 0;
                limit = HelperLimit.LeadBraking;
            }
            else if (!leadAgrees)
            {
                wanted = 0;
                limit = leadNeutral ? HelperLimit.LeadNeutral : HelperLimit.LeadOpposing;
            }
            else if (input.DrivetrainMaxSpeed > 0 && Math.Abs(input.LocoForwardSpeed) >= input.DrivetrainMaxSpeed)
            {
                wanted = 0;
                limit = HelperLimit.TopSpeed;
            }
            else
            {
                wanted = Clamp(input.LeadThrottle, 0, 1);
            }

            var throttleWas = throttle;
            var sand = false;
            if (wanted <= 0.001)
            {
                throttle = 0;
                sandBurstUntil = double.NegativeInfinity;
                wasSlipping = input.Slipping;
                lastSlipLevel = input.Slipping ? input.SlipLevel : 0;
            }
            else
            {
                if (input.HelperIsSteam)
                {
                    // Steam regulator follows the lead directly without diesel notch-up lag.
                    throttle = wanted;
                }
                else
                {
                    var reverserMatches = (input.CurrentReverser > 0.6 && ownForward) || (input.CurrentReverser < 0.4 && !ownForward);
                    if (!reverserMatches)
                    {
                        throttle = 0;
                    }
                    else if (input.PowerCut)
                    {
                        // Keep a small demand while a manual gearbox engages/shifts without winding up throttle.
                        throttle = Math.Min(wanted, Math.Max(throttleWas, wanted > 0.05 ? 0.1 : 0));
                    }
                    else
                    {
                        throttle = wanted > throttleWas
                            ? Math.Min(wanted, throttleWas + DieselThrottleRate * dt)
                            : wanted;
                    }
                }

                // 1. Wheelslip cut & recovery ceiling (helper's own wheels only).
                if (input.Slipping)
                {
                    var catching = wasSlipping && input.SlipLevel > 0 && lastSlipLevel > 0
                        && input.SlipLevel < lastSlipLevel * 0.85 && input.GripShare < 1;
                    if (catching)
                        throttle = Math.Min(throttle, throttleWas);
                    else
                    {
                        var cut = t.SlipCut * dt + (wasSlipping ? 0 : t.SlipInitialCut);
                        throttle = Math.Max(0, Math.Min(throttle, throttleWas) - cut);
                    }
                    slipCeiling = throttle;
                    if (!wasSlipping)
                    {
                        slipHold = clock - slipUntil < t.SlipRepeatWithin
                            ? Math.Min(t.SlipHoldMost, Math.Max(t.SlipHold, slipHold * 2))
                            : t.SlipHold;
                        sandFor = clock - sandUntil < t.SandRepeatWithin
                            ? Math.Min(t.SandMost, Math.Max(t.SandFor, sandFor * 2))
                            : t.SandFor;
                    }
                    var hold = slipCeiling < 0.05 ? Math.Min(slipHold, 2.0) : slipHold;
                    slipUntil = clock + hold;
                    sandUntil = clock + sandFor;
                    limit = HelperLimit.WheelSlip;
                }
                else if (slipCeiling < 1)
                {
                    if (clock >= slipUntil)
                        slipCeiling = Math.Min(1, slipCeiling + t.SlipRecovery * dt);
                    if (throttle > slipCeiling)
                    {
                        throttle = slipCeiling;
                        if (limit == HelperLimit.None)
                            limit = HelperLimit.WheelSlip;
                    }
                }
                wasSlipping = input.Slipping;
                lastSlipLevel = input.Slipping ? input.SlipLevel : 0;

                // 2. Motor / transmission overheating ease (100..115 °C normalized band).
                if (!input.HelperIsSteam && input.MotorHeat > t.MotorEaseFrom)
                {
                    var most = Math.Max(t.MotorEaseFloor, 1.0 - (input.MotorHeat - t.MotorEaseFrom) / t.MotorEaseSpan);
                    if (throttle > most)
                    {
                        throttle = most;
                        limit = HelperLimit.HotMotors;
                    }
                }

                // 3. Rail-grip proactive hold and ease-back (when not actively slipping).
                var adhesion = input.RailAdhesion > 0 ? Clamp(input.RailAdhesion, 0.2, 1.0) : 1.0;
                var poorRail = adhesion < t.PoorRailAdhesion;
                var lowSand = input.SandLevel.HasValue && input.SandLevel.Value < t.SandLowShare;
                var unsandedGrip = Math.Max(input.GripShare, input.UnsandedGripShare);
                if (!input.Slipping && input.GripShare > 0)
                {
                    var speed = Math.Abs(input.LocoForwardSpeed);
                    var nextGrip = !input.HelperIsSteam && speed >= 0.25 && throttleWas >= 0.15
                        ? input.GripShare * (throttleWas + t.GripStep) / throttleWas
                        : input.GripShare;
                    var unsandedConserveHold = !input.Standing && unsandedGrip > t.SandEaseHold && (poorRail || lowSand || unsandedGrip > input.GripShare * 1.05);
                    var gripNear = input.GripShare > t.GripEaseFrom || nextGrip > t.GripNextMost || unsandedConserveHold;
                    if (gripNear && throttle > throttleWas)
                    {
                        throttle = throttleWas;
                        if (limit == HelperLimit.None)
                            limit = HelperLimit.RailGrip;
                    }
                    if (input.GripShare > t.GripMost)
                    {
                        var backed = Math.Max(throttleWas * t.GripEaseFrom / input.GripShare, Math.Min(throttle, throttleWas) - t.GripCut * dt);
                        if (backed < throttle)
                        {
                            throttle = backed;
                            limit = HelperLimit.RailGrip;
                        }
                        slipCeiling = Math.Min(slipCeiling, throttle);
                        if (slipUntil < clock + t.GripHold)
                            slipUntil = clock + t.GripHold;
                    }
                    else if (!input.Standing && unsandedGrip > t.SandEaseMost && (poorRail || lowSand || unsandedGrip > input.GripShare * 1.05))
                    {
                        var backed = Math.Max(throttleWas * t.SandEaseHold / unsandedGrip, Math.Min(throttle, throttleWas) - t.GripCut * dt);
                        if (backed < throttle)
                        {
                            throttle = backed;
                            limit = HelperLimit.RailGrip;
                        }
                    }
                }

                // 4. Traction generator current cap (prevent immediate fuse blow at low speed).
                if (!input.HelperIsSteam)
                {
                    if (input.AmpsShare > t.AmpsEaseFrom && throttle > throttleWas)
                    {
                        throttle = throttleWas;
                        limit = HelperLimit.AmpsLimit;
                    }
                    if (input.AmpsShare > t.AmpsMost)
                    {
                        throttle = Math.Max(0, Math.Min(throttle, throttleWas) - t.SlipCut * dt);
                        limit = HelperLimit.AmpsLimit;
                    }
                }

                // 5. Non-latching burst and post-slip sanding (never while standing unless actively slipping; rationed below 1/3 box).
                var sandOn = poorRail ? t.SandPoorRailGripOn : t.SandGripOn;
                if (throttle <= 0.01 || input.PowerCut || input.Standing || lowSand)
                    sandBurstUntil = double.NegativeInfinity;
                else if (clock >= sandCooldownUntil && unsandedGrip >= sandOn)
                {
                    sandBurstUntil = clock + t.SandBurst;
                    sandCooldownUntil = sandBurstUntil + t.SandCooldown;
                }
                sand = input.Slipping
                    || (!input.Standing && !input.PowerCut && (
                        (clock < sandUntil && (throttle > 0.01 || wanted > 0.05))
                        || (!lowSand && throttle > 0.01 && clock < sandBurstUntil)));
            }

            double? steamReverser = null;
            if (input.HelperIsSteam)
            {
                if (input.LeadIsSteam)
                {
                    // Preserve exact steam-behind-steam behavior (plus full-gear drifting safety when shut off on the move).
                    if (throttle < SteamGear.ShutThrottle && Math.Abs(input.LocoForwardSpeed) >= SteamGear.MovingSpeed)
                    {
                        steamReverser = input.LocoForwardSpeed > 0 ? 1.0 : 0.0;
                    }
                    else
                    {
                        var ownCutoff = Math.Max(leadCutoff, input.Standing ? 1.0 : 0.25);
                        steamReverser = ownForward ? 0.5 + 0.5 * ownCutoff : 0.5 - 0.5 * ownCutoff;
                    }
                }
                else
                {
                    // Steam helper behind a diesel or electric lead: choose cutoff from speed and regulator.
                    steamReverser = SteamGear.Reverser(input.LocoForwardSpeed, throttle, ownForward, input.CurrentReverser);
                }
            }

            return new HelperOutput
            {
                Throttle = Clamp(throttle, 0, 1),
                LocoBrake = 0,
                Sand = sand,
                Forward = ownForward,
                SteamReverser = steamReverser,
                Limit = limit,
            };
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
