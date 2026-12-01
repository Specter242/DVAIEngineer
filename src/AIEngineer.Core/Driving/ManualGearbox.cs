using System;
using System.Collections.Generic;

namespace AIEngineer.Core.Driving
{
    /// <summary>One usable gear combination across one or more manual gearboxes.</summary>
    public sealed class GearStep
    {
        public GearStep(int[] notches, double ratio)
        {
            Notches = notches;
            Ratio = ratio;
        }

        /// <summary>Zero-based gear index on each gearbox.</summary>
        public int[] Notches { get; }

        /// <summary>Combined gear ratio across all gearboxes (higher = lower speed, more torque).</summary>
        public double Ratio { get; }

        public override string ToString()
        {
            if (Notches.Length == 1)
                return $"{Notches[0]} ({Ratio:F2})";
            return $"{string.Join("-", Notches)} ({Ratio:F2})";
        }
    }

    /// <summary>Phase of the manual gearbox shift interlock.</summary>
    public enum GearboxPhase
    {
        /// <summary>In gear and driving normally.</summary>
        Ready,

        /// <summary>Holding throttle and dynamic brake at zero before moving gear levers.</summary>
        Cutting,

        /// <summary>Gear levers moved; waiting for every transmission to confirm the new notch and ratio with power off.</summary>
        Shifting,

        /// <summary>A gear shift timed out before the sim confirmed completion; power stays cut until it matches or resets.</summary>
        Faulted,
    }

    /// <summary>What the manual gearbox sees each tick.</summary>
    public struct GearboxInput
    {
        /// <summary>Seconds since the last tick.</summary>
        public double Dt;

        /// <summary>Current engine speed, RPM.</summary>
        public double EngineRpm;

        /// <summary>Engine idle speed, RPM.</summary>
        public double IdleRpm;

        /// <summary>Engine redline speed, RPM (above this, over-rev damage occurs).</summary>
        public double MaxRpm;

        /// <summary>Absolute measured wheel speed from traction sim, RPM.</summary>
        public double AbsWheelRpm;

        /// <summary>Absolute rolling wheel speed derived from vehicle speed and wheel radius, RPM (protects against locked-wheel slide reading near zero).</summary>
        public double RollingWheelRpm;

        /// <summary>Fixed drivetrain multiplier along the traced wheel-to-shaft path outside the manual boxes (1 if none).</summary>
        public double FixedRatio;

        /// <summary>Combined actual gear ratio currently reported by all manual transmissions (product of gearRatioReadOut).</summary>
        public double CurrentActualRatio;

        /// <summary>Optional per-box actual gear ratios (gearRatioReadOut of each SmoothTransmission) so staged shifts through neutral confirm every box individually.</summary>
        public double[] CurrentBoxRatios;

        /// <summary>Highest throttle reading across the throttle control and every transmission's throttle reader (0..1).</summary>
        public double ActualThrottle;

        /// <summary>Highest retarder/dynamic brake reading across the control and every transmission's retarder reader (0..1).</summary>
        public double ActualDynamic;

        /// <summary>Desired throttle from the speed controller (0..1).</summary>
        public double WantThrottle;

        /// <summary>Desired dynamic brake / retarder from the speed controller (0..1).</summary>
        public double WantDynamic;

        /// <summary>Absolute train speed, m/s.</summary>
        public double Speed;

        /// <summary>Whether the train is standing still.</summary>
        public bool Standing;

        /// <summary>Whether driven wheels are currently slipping (measured wheel RPM reads artificially high).</summary>
        public bool Slipping;

        /// <summary>Whether any gearbox reports a gear transition still in progress.</summary>
        public bool GearChanging;

        /// <summary>Current zero-based notch index read back from each gearbox.</summary>
        public int[] CurrentNotches;
    }

    /// <summary>What the manual gearbox commands this tick.</summary>
    public struct GearboxOutput
    {
        /// <summary>True during Cutting, Shifting, and Faulted: throttle and dynamic brake must be held strictly at zero.</summary>
        public bool CutPower;

        /// <summary>True when gear levers should be moved to <see cref="TargetNotches"/>.</summary>
        public bool WriteGears;

        /// <summary>True when a shift failed to confirm in time and power is being held cut for safety.</summary>
        public bool ShiftFailed;

        /// <summary>Smooth post-shift throttle multiplier (0..1) applied once <see cref="CutPower"/> clears.</summary>
        public double ThrottleScale;

        /// <summary>Target zero-based notch for each gearbox (valid when <see cref="WriteGears"/> is true).</summary>
        public int[] TargetNotches;

        /// <summary>Current interlock phase.</summary>
        public GearboxPhase Phase;
    }

    /// <summary>
    /// Automatic shifting controller for diesel-mechanical locomotives with one
    /// or more <c>ManualTransmissionInput</c>/<c>SmoothTransmission</c> gearboxes
    /// (DM3's 3x3 two-box, DM1U's N+6 single-box, and modded equivalents).
    /// Builds a clean monotonic gear ladder, enforces an exact zero-power-shift
    /// interlock matching stock <c>SmoothTransmission</c>'s <c>&gt; 0</c> predicate,
    /// stages opposite-direction two-box shifts ratio-reducing-lever first so
    /// independent transition curves can never spike shaft RPM, bounds downshifts
    /// and neutral engagement by both measured and vehicle-speed rolling RPM,
    /// revalidates the target immediately before writing, confirms notch and ratio
    /// readback before restoring power, and refuses unsafe overspeed engagement.
    /// </summary>
    public sealed class ManualGearbox
    {
        /// <summary>Share of max RPM at which to upshift under throttle.</summary>
        public const double UpshiftPowerShare = 0.84;

        /// <summary>Share of max RPM at which to upshift when coasting or braking.</summary>
        public const double UpshiftCoastShare = 0.88;

        /// <summary>Emergency over-rev threshold: upshifts immediately, bypassing cooldown.</summary>
        public const double EmergencyUpshiftShare = 0.92;

        /// <summary>Safe ceiling for projected RPM after a downshift or neutral engagement (share of max RPM).</summary>
        public const double DownshiftMaxProjectedShare = 0.72;

        /// <summary>Safe ceiling for projected RPM when downshifting while coasting/braking.</summary>
        public const double DownshiftCoastProjectedShare = 0.64;

        /// <summary>Safe ceiling for worst-case simultaneous multi-box transition ratio (share of max RPM).</summary>
        public const double WorstCaseTransitionMaxShare = 0.92;

        /// <summary>Top-gear cruising speed cap as a share of engine redline RPM.</summary>
        public const double TopGearSafeRpmShare = 0.88;

        /// <summary>Safe speed cap as a share of redline RPM while waiting in neutral to engage top gear.</summary>
        public const double NeutralEngageRpmShare = 0.68;

        /// <summary>Seconds throttle and dynamic brake must continuously read exact zero before moving gear levers.</summary>
        public const double CutSettleSeconds = 0.15;

        /// <summary>Maximum seconds to wait in Cutting for controls to reach exact zero before aborting.</summary>
        public const double CutAbortSeconds = 2.0;

        /// <summary>Minimum seconds between normal shifts (bypassed by emergency over-rev).</summary>
        public const double ShiftCooldownSeconds = 2.0;

        /// <summary>Seconds over which throttle ramps back smoothly after a shift completes.</summary>
        public const double PostShiftRampSeconds = 0.8;

        /// <summary>Speed below which the gearbox prefers 1st gear when not in neutral, m/s.</summary>
        public const double CrawlSpeed = 0.5;

        private readonly double[][] boxRatios;
        private readonly GearStep[] ladder;
        private readonly double transitionTime;
        private readonly int[] finalNotches;
        private readonly int[] stageNotches;

        private GearboxPhase phase = GearboxPhase.Ready;
        private double clock;
        private double phaseElapsed;
        private double zeroElapsed;
        private bool sawZero;
        private double cooldownUntil = double.NegativeInfinity;
        private double rampStart = double.NegativeInfinity;
        private bool hasSecondStage;
        private bool onSecondStage;
        private bool pendingDownshift;
        private double pendingCeiling;

        public ManualGearbox(double[][] boxRatios, double transitionTime = 1.0)
        {
            if (boxRatios == null || boxRatios.Length == 0)
                throw new ArgumentException("At least one gearbox is required.", nameof(boxRatios));
            for (var i = 0; i < boxRatios.Length; i++)
            {
                if (boxRatios[i] == null || boxRatios[i].Length == 0)
                    throw new ArgumentException($"Gearbox {i} has no gears.", nameof(boxRatios));
            }
            this.boxRatios = boxRatios;
            this.transitionTime = Math.Max(0, transitionTime);
            ladder = BuildLadder(boxRatios);
            if (ladder.Length == 0)
                throw new ArgumentException("Gearboxes have no positive-ratio driving gears.", nameof(boxRatios));
            finalNotches = new int[boxRatios.Length];
            stageNotches = new int[boxRatios.Length];
            CopyNotches(ladder[0].Notches, finalNotches);
            CopyNotches(ladder[0].Notches, stageNotches);
        }

        /// <summary>Number of individual manual gearboxes controlled (1 for DM1U, 2 for DM3).</summary>
        public int BoxCount => boxRatios.Length;

        /// <summary>Ordered working gear ladder from lowest speed (highest ratio) to highest speed (lowest ratio).</summary>
        public IReadOnlyList<GearStep> Ladder => ladder;

        /// <summary>Current interlock phase.</summary>
        public GearboxPhase Phase => phase;

        /// <summary>Whether power is currently held cut (Cutting, Shifting, or Faulted).</summary>
        public bool Busy => phase != GearboxPhase.Ready;

        /// <summary>Highest-speed (lowest-ratio) gear ratio on the ladder.</summary>
        public double TopGearRatio => ladder[ladder.Length - 1].Ratio;

        /// <summary>Lowest-speed (highest-ratio) gear ratio on the ladder.</summary>
        public double FirstGearRatio => ladder[0].Ratio;

        /// <summary>Resets internal timers and cancels any pending shift (e.g. on release).</summary>
        public void Reset()
        {
            phase = GearboxPhase.Ready;
            phaseElapsed = 0;
            zeroElapsed = 0;
            sawZero = false;
            hasSecondStage = false;
            onSecondStage = false;
            pendingDownshift = false;
            cooldownUntil = double.NegativeInfinity;
            rampStart = double.NegativeInfinity;
        }

        /// <summary>Combined gear ratio for the given per-box notch indices (0 if any box is in neutral).</summary>
        public double CombinedRatio(int[] notches)
        {
            if (notches == null || notches.Length != boxRatios.Length)
                return 0;
            var ratio = 1.0;
            for (var i = 0; i < boxRatios.Length; i++)
            {
                var idx = ClampIndex(notches[i], boxRatios[i].Length);
                var r = boxRatios[i][idx];
                if (r <= 0)
                    return 0;
                ratio *= r;
            }
            return ratio;
        }

        /// <summary>
        /// Combined ratio at the midpoint (t = 0.5) of moving every box linearly
        /// from <paramref name="from"/> to <paramref name="to"/> simultaneously.
        /// </summary>
        public double MidpointRatio(int[] from, int[] to)
        {
            var ratio = 1.0;
            for (var i = 0; i < boxRatios.Length; i++)
            {
                var r0 = boxRatios[i][ClampIndex(from[i], boxRatios[i].Length)];
                var r1 = boxRatios[i][ClampIndex(to[i], boxRatios[i].Length)];
                ratio *= 0.5 * (r0 + r1);
            }
            return ratio;
        }

        /// <summary>
        /// Worst-case (maximum possible) combined ratio if every box moves
        /// independently with arbitrary transition times and ease curves.
        /// </summary>
        public double WorstCaseRatio(int[] from, int[] to)
        {
            var ratio = 1.0;
            for (var i = 0; i < boxRatios.Length; i++)
            {
                var r0 = boxRatios[i][ClampIndex(from[i], boxRatios[i].Length)];
                var r1 = boxRatios[i][ClampIndex(to[i], boxRatios[i].Length)];
                ratio *= Math.Max(r0, r1);
            }
            return ratio;
        }

        /// <summary>Number of gears in box <paramref name="box"/>.</summary>
        public int GearCount(int box) => boxRatios[box].Length;

        /// <summary>
        /// Safe wheel speed limit (RPM) for the locomotive's top gear; if currently
        /// in neutral above safe engagement speed, returns the lower neutral-engagement
        /// wheel RPM cap so the speed controller slows the train until top gear is safe.
        /// </summary>
        public double SafeWheelRpmLimit(double maxRpm, double fixedRatio, bool inNeutral)
        {
            if (maxRpm <= 1 || fixedRatio <= 0 || TopGearRatio <= 0)
                return 0;
            var share = inNeutral ? NeutralEngageRpmShare : TopGearSafeRpmShare;
            return maxRpm * share / (TopGearRatio * fixedRatio);
        }

        /// <summary>Advances the gearbox state machine by one tick.</summary>
        public GearboxOutput Update(GearboxInput input)
        {
            var dt = Math.Max(0, input.Dt);
            clock += dt;
            var fixedRatio = input.FixedRatio > 0 ? input.FixedRatio : 1.0;
            var maxRpm = input.MaxRpm > 1 ? input.MaxRpm : 1000.0;
            var idleRpm = input.IdleRpm > 0 && input.IdleRpm < maxRpm ? input.IdleRpm : maxRpm * 0.3;
            var currentNotches = input.CurrentNotches;
            var currentRatio = CombinedRatio(currentNotches);
            // Bounding by both measured wheel RPM and vehicle-speed rolling RPM prevents
            // locked-wheel slide (where TractionPortsFeeder lerps wheelRpm toward 0) from
            // tricking the gearbox into money-shifting into a low gear.
            var rollingRpm = Math.Max(0, input.RollingWheelRpm);
            var measuredRpm = Math.Max(0, input.AbsWheelRpm);
            var safeWheelRpm = Math.Max(measuredRpm, rollingRpm);

            if (phase == GearboxPhase.Faulted)
            {
                var active = ActiveTarget();
                var targetRatio = CombinedRatio(active);
                if (IsConfirmed(input, currentNotches, active, targetRatio))
                {
                    phase = GearboxPhase.Ready;
                    phaseElapsed = 0;
                    zeroElapsed = 0;
                    hasSecondStage = false;
                    onSecondStage = false;
                    cooldownUntil = clock + ShiftCooldownSeconds;
                    rampStart = clock;
                }
                else
                {
                    return new GearboxOutput
                    {
                        CutPower = true,
                        WriteGears = false,
                        ShiftFailed = true,
                        ThrottleScale = 0,
                        TargetNotches = active,
                        Phase = phase,
                    };
                }
            }
            else if (phase == GearboxPhase.Cutting)
            {
                phaseElapsed += dt;
                // Match stock SmoothTransmission.cs:91 exact > 0f predicate. Start timing only
                // AFTER the first observed zero so a single zero sample at 5 Hz (dt = 0.2 s)
                // cannot immediately credit the preceding powered interval.
                var controlsZero = input.ActualThrottle <= 0.0 && input.ActualDynamic <= 0.0;
                if (controlsZero)
                {
                    if (sawZero)
                        zeroElapsed += dt;
                    else
                        sawZero = true;
                }
                else
                {
                    sawZero = false;
                    zeroElapsed = 0;
                }

                var settled = IsConfirmed(input, currentNotches, currentNotches, currentRatio);
                if (controlsZero && sawZero && zeroElapsed >= CutSettleSeconds && settled)
                {
                    // Revalidate destination immediately before committing levers against live wheel + rolling RPM.
                    if (!RevalidateBeforeCommit(currentNotches, currentRatio, safeWheelRpm, fixedRatio, maxRpm))
                    {
                        phase = GearboxPhase.Ready;
                        phaseElapsed = 0;
                        zeroElapsed = 0;
                        sawZero = false;
                        cooldownUntil = clock + 0.5;
                        return ReadyOutput();
                    }

                    PrepareStages(currentNotches, finalNotches, safeWheelRpm, fixedRatio, maxRpm);
                    phase = GearboxPhase.Shifting;
                    phaseElapsed = 0;
                    return new GearboxOutput
                    {
                        CutPower = true,
                        WriteGears = true,
                        ThrottleScale = 0,
                        TargetNotches = ActiveTarget(),
                        Phase = phase,
                    };
                }

                var maxCutWait = controlsZero && !settled ? Math.Max(CutAbortSeconds, transitionTime + 2.0) : CutAbortSeconds;
                if (phaseElapsed >= maxCutWait)
                {
                    // Never power-shift if something prevented controls from reaching exact zero
                    // or an in-flight external transition never settled. If a box is still unsettled,
                    // keep CutPower = true even on the timeout tick so power is never restored mid-shift.
                    phase = GearboxPhase.Ready;
                    phaseElapsed = 0;
                    zeroElapsed = 0;
                    sawZero = false;
                    cooldownUntil = clock + 1.0;
                    if (!settled)
                    {
                        return new GearboxOutput
                        {
                            CutPower = true,
                            WriteGears = false,
                            ThrottleScale = 0,
                            TargetNotches = currentNotches,
                            Phase = phase,
                        };
                    }
                    return ReadyOutput();
                }

                return new GearboxOutput
                {
                    CutPower = true,
                    WriteGears = false,
                    ThrottleScale = 0,
                    TargetNotches = finalNotches,
                    Phase = phase,
                };
            }
            else if (phase == GearboxPhase.Shifting)
            {
                phaseElapsed += dt;
                // Track continuous exact-zero dwell throughout the transition so a transient
                // positive throttle/retarder reading during Stage 1 forces a full zero re-settle
                // before Stage 2 can write its lever.
                var controlsZero = input.ActualThrottle <= 0.0 && input.ActualDynamic <= 0.0;
                if (controlsZero)
                {
                    if (sawZero)
                        zeroElapsed += dt;
                    else
                        sawZero = true;
                }
                else
                {
                    sawZero = false;
                    zeroElapsed = 0;
                }

                var active = ActiveTarget();
                var stageRatio = CombinedRatio(active);
                var confirmed = IsConfirmed(input, currentNotches, active, stageRatio);

                if (confirmed)
                {
                    if (hasSecondStage && !onSecondStage)
                    {
                        // Revalidate Stage 2 against live wheel RPM before moving ratio-increasing lever(s).
                        var stage2Projected = safeWheelRpm * CombinedRatio(finalNotches) * fixedRatio / maxRpm;
                        var limit = pendingDownshift ? pendingCeiling : 0.90;
                        if (stage2Projected > limit && CombinedRatio(finalNotches) > stageRatio + 1e-6)
                        {
                            // Staying at Stage 1 (which already lowered ratio safely) avoids over-rev!
                            hasSecondStage = false;
                            phase = GearboxPhase.Ready;
                            phaseElapsed = 0;
                            zeroElapsed = 0;
                            sawZero = false;
                            cooldownUntil = clock + ShiftCooldownSeconds;
                            rampStart = clock;
                            return ReadyOutput();
                        }

                        // Ensure throttle & retarder stayed continuously at exact zero for CutSettleSeconds
                        // before writing Stage 2; otherwise re-enter Cutting keeping current zero dwell.
                        if (!(controlsZero && sawZero && zeroElapsed >= CutSettleSeconds))
                        {
                            phase = GearboxPhase.Cutting;
                            phaseElapsed = 0;
                            hasSecondStage = false;
                            onSecondStage = false;
                            return new GearboxOutput
                            {
                                CutPower = true,
                                WriteGears = false,
                                ThrottleScale = 0,
                                TargetNotches = finalNotches,
                                Phase = phase,
                            };
                        }

                        onSecondStage = true;
                        phaseElapsed = 0;
                        return new GearboxOutput
                        {
                            CutPower = true,
                            WriteGears = true,
                            ThrottleScale = 0,
                            TargetNotches = finalNotches,
                            Phase = phase,
                        };
                    }

                    phase = GearboxPhase.Ready;
                    phaseElapsed = 0;
                    zeroElapsed = 0;
                    sawZero = false;
                    hasSecondStage = false;
                    onSecondStage = false;
                    cooldownUntil = clock + ShiftCooldownSeconds;
                    rampStart = clock;
                }
                else
                {
                    var maxHold = Math.Max(0.5, transitionTime) + 1.5;
                    if (phaseElapsed >= maxHold)
                    {
                        // Sim never confirmed the gear change: hold power cut instead of risking a late power-shift.
                        phase = GearboxPhase.Faulted;
                        phaseElapsed = 0;
                        return new GearboxOutput
                        {
                            CutPower = true,
                            WriteGears = false,
                            ShiftFailed = true,
                            ThrottleScale = 0,
                            TargetNotches = active,
                            Phase = phase,
                        };
                    }

                    return new GearboxOutput
                    {
                        CutPower = true,
                        WriteGears = true,
                        ThrottleScale = 0,
                        TargetNotches = active,
                        Phase = phase,
                    };
                }
            }

            // Phase == Ready: if an external/player-initiated transmission transition is still in flight
            // (gearChangeInProgress or actual box ratios have not yet reached currentNotches), hold
            // power cut and wait for every box to settle before planning or committing any shift.
            if (!IsConfirmed(input, currentNotches, currentNotches, currentRatio))
            {
                return new GearboxOutput
                {
                    CutPower = true,
                    WriteGears = false,
                    ThrottleScale = 0,
                    TargetNotches = currentNotches,
                    Phase = phase,
                };
            }

            // Phase == Ready: decide whether a shift is needed.
            var wantIndex = ChooseTargetGear(input, currentNotches, currentRatio, measuredRpm, rollingRpm, safeWheelRpm, fixedRatio, idleRpm, maxRpm, out var isDown, out var downCeiling);
            if (wantIndex >= 0 && !NotchesEqual(currentNotches, ladder[wantIndex].Notches))
            {
                CopyNotches(ladder[wantIndex].Notches, finalNotches);
                pendingDownshift = isDown;
                pendingCeiling = downCeiling;
                phase = GearboxPhase.Cutting;
                phaseElapsed = 0;
                zeroElapsed = 0;
                sawZero = false;
                hasSecondStage = false;
                onSecondStage = false;
                return new GearboxOutput
                {
                    CutPower = true,
                    WriteGears = false,
                    ThrottleScale = 0,
                    TargetNotches = finalNotches,
                    Phase = phase,
                };
            }

            return ReadyOutput();
        }

        private GearboxOutput ReadyOutput()
        {
            var ramp = 1.0;
            if (PostShiftRampSeconds > 0 && clock < rampStart + PostShiftRampSeconds)
            {
                var t = Math.Max(0, Math.Min(1, (clock - rampStart) / PostShiftRampSeconds));
                ramp = 0.25 + 0.75 * t;
            }
            return new GearboxOutput
            {
                CutPower = false,
                WriteGears = false,
                ThrottleScale = ramp,
                TargetNotches = finalNotches,
                Phase = phase,
            };
        }

        private int[] ActiveTarget() => hasSecondStage && !onSecondStage ? stageNotches : finalNotches;

        /// <summary>
        /// True when every box is idle and its actual ratio has settled to
        /// <paramref name="currentNotches"/> (no external or AI shift in flight).
        /// </summary>
        public bool IsSettled(int[] currentNotches, double[] currentBoxRatios, double currentActualRatio, bool gearChanging)
        {
            if (gearChanging || currentNotches == null || currentNotches.Length != boxRatios.Length)
                return false;
            if (currentBoxRatios != null && currentBoxRatios.Length == boxRatios.Length)
            {
                for (var i = 0; i < boxRatios.Length; i++)
                {
                    var wantR = boxRatios[i][ClampIndex(currentNotches[i], boxRatios[i].Length)];
                    var tolBox = Math.Max(0.05, Math.Abs(wantR) * 0.02);
                    if (Math.Abs(currentBoxRatios[i] - wantR) > tolBox)
                        return false;
                }
                return true;
            }
            var expected = CombinedRatio(currentNotches);
            var tol = Math.Max(0.05, Math.Abs(expected) * 0.02);
            return Math.Abs(currentActualRatio - expected) <= tol;
        }

        /// <summary>
        /// True when standing or crawling in a higher/non-first gear where
        /// <see cref="Update"/> will immediately cut power to downshift to 1st gear.
        /// </summary>
        public bool WouldShiftAtStand(int[] currentNotches, double speed, bool standing, double safeWheelRpm, double fixedRatio, double maxRpm)
        {
            if (currentNotches == null || currentNotches.Length != boxRatios.Length || ladder.Length == 0)
                return false;
            var ratio = CombinedRatio(currentNotches);
            if (ratio <= 0)
                return true;
            if (!standing && Math.Abs(speed) >= CrawlSpeed)
                return false;
            if (FindLadderIndex(currentNotches) == 0)
                return false;
            var fixedR = fixedRatio > 0 ? fixedRatio : 1.0;
            var max = maxRpm > 1 ? maxRpm : 1000.0;
            return Math.Max(0, safeWheelRpm) * ladder[0].Ratio * fixedR / max <= DownshiftMaxProjectedShare;
        }

        private bool IsConfirmed(GearboxInput input, int[] currentNotches, int[] expectedNotches, double expectedRatio)
        {
            if (!NotchesEqual(currentNotches, expectedNotches))
                return false;
            return IsSettled(expectedNotches, input.CurrentBoxRatios, input.CurrentActualRatio, input.GearChanging);
        }

        private bool RevalidateBeforeCommit(int[] currentNotches, double currentRatio, double safeWheelRpm, double fixedRatio, double maxRpm)
        {
            if (NotchesEqual(currentNotches, finalNotches))
                return false;
            var destRatio = CombinedRatio(finalNotches);
            if (destRatio <= 0)
                return false;

            // Engaging from neutral or downshifting to a higher ratio: recheck projected RPM at live wheel + rolling speed.
            if (currentRatio <= 0 || destRatio > currentRatio + 1e-6)
            {
                var ceiling = pendingDownshift ? pendingCeiling : DownshiftMaxProjectedShare;
                var projected = safeWheelRpm * destRatio * fixedRatio / maxRpm;
                if (projected <= ceiling)
                    return true;
                // No longer safe (e.g. locked wheels released during the cut, or train picked up speed).
                // Pick the lowest gear that IS still safe, or cancel if none is safe (staying in neutral / current gear).
                var safeIdx = BestSafeGearForSpeed(safeWheelRpm, fixedRatio, maxRpm, ceiling);
                if (safeIdx < 0)
                    return false;
                if (currentRatio > 0 && ladder[safeIdx].Ratio <= currentRatio + 1e-6)
                    return false;
                CopyNotches(ladder[safeIdx].Notches, finalNotches);
                return !NotchesEqual(currentNotches, finalNotches);
            }

            return true;
        }

        /// <summary>
        /// Plans a single-stage simultaneous shift if worst-case independent box
        /// transitions stay safely below redline, or a two-stage shift moving the
        /// ratio-reducing lever(s) first and the ratio-increasing lever(s) second.
        /// </summary>
        private void PrepareStages(int[] from, int[] to, double safeWheelRpm, double fixedRatio, double maxRpm)
        {
            hasSecondStage = false;
            onSecondStage = false;
            if (boxRatios.Length <= 1 || from == null || from.Length != boxRatios.Length)
                return;

            var anyDown = false;
            var anyUp = false;
            for (var i = 0; i < boxRatios.Length; i++)
            {
                var r0 = boxRatios[i][ClampIndex(from[i], boxRatios[i].Length)];
                var r1 = boxRatios[i][ClampIndex(to[i], boxRatios[i].Length)];
                if (r1 < r0 - 1e-6)
                    anyDown = true;
                else if (r1 > r0 + 1e-6)
                    anyUp = true;
            }

            // If all moving boxes change ratio in the same direction, ratio moves monotonically: 1 stage.
            if (!(anyDown && anyUp))
                return;

            // Opposite-direction lever moves: check worst-case corner ratio max(r0, r1) across boxes.
            var worstShare = WorstCaseRatio(from, to) * safeWheelRpm * fixedRatio / maxRpm;
            if (worstShare <= WorstCaseTransitionMaxShare)
                return;

            // Stage 1: move ONLY the ratio-reducing lever(s) first (even if another box stays at 0/neutral:
            // IsConfirmed verifies each box's individual ratio before Stage 2 engages the raising box!).
            // Stage 2: move the ratio-increasing lever(s) once Stage 1 is confirmed.
            for (var i = 0; i < boxRatios.Length; i++)
            {
                var r0 = boxRatios[i][ClampIndex(from[i], boxRatios[i].Length)];
                var r1 = boxRatios[i][ClampIndex(to[i], boxRatios[i].Length)];
                stageNotches[i] = r1 < r0 - 1e-6 ? to[i] : from[i];
            }
            if (!NotchesEqual(stageNotches, from) && !NotchesEqual(stageNotches, to))
                hasSecondStage = true;
        }

        private int ChooseTargetGear(
            GearboxInput input,
            int[] currentNotches,
            double currentRatio,
            double measuredRpm,
            double rollingRpm,
            double safeWheelRpm,
            double fixedRatio,
            double idleRpm,
            double maxRpm,
            out bool isDownshift,
            out double downCeiling)
        {
            isDownshift = false;
            downCeiling = DownshiftMaxProjectedShare;

            var rpmShare = input.EngineRpm / maxRpm;
            // During wheel slip, measured wheel RPM spikes artificially; rely on rolling RPM + actual engine RPM.
            var upshiftWheelRpm = input.Slipping ? rollingRpm : safeWheelRpm;
            var drivenShare = currentRatio > 0 ? upshiftWheelRpm * currentRatio * fixedRatio / maxRpm : 0;
            var peakShare = Math.Max(rpmShare, drivenShare);
            var idleShare = idleRpm / maxRpm;

            // 1. Currently in Neutral (e.g. DM1U gear 0): engage a safe driving gear when power is asked.
            // Never engage an overspeed gear; stay in neutral until speed drops under the drivetrain limit.
            if (currentRatio <= 0)
            {
                if (input.WantThrottle <= 0.01)
                    return -1;
                isDownshift = true;
                downCeiling = DownshiftMaxProjectedShare;
                return BestSafeGearForSpeed(safeWheelRpm, fixedRatio, maxRpm, DownshiftMaxProjectedShare);
            }

            var currentIdx = FindLadderIndex(currentNotches);

            // 2. Emergency over-rev protection (bypasses cooldown, works while coasting or braking too).
            if (peakShare >= EmergencyUpshiftShare)
            {
                var up = PickHigherGear(currentRatio, currentIdx, safeWheelRpm, fixedRatio, maxRpm, targetShare: 0.78);
                if (up >= 0)
                    return up;
            }

            var coolingDown = clock < cooldownUntil;

            // 3. Standing or crawling: return to 1st gear so starts always have full low-gear torque.
            // Bound by safeWheelRpm (includes rolling speed) so locked wheels never force 1st at speed.
            if (input.Standing || input.Speed < CrawlSpeed)
            {
                if (currentIdx != 0 && (!coolingDown || input.WantThrottle > 0.05))
                {
                    if (safeWheelRpm * ladder[0].Ratio * fixedRatio / maxRpm <= DownshiftMaxProjectedShare)
                    {
                        isDownshift = true;
                        downCeiling = DownshiftMaxProjectedShare;
                        return 0;
                    }
                }
                return -1;
            }

            if (coolingDown)
                return -1;

            // 4. Normal upshift (suppress bogus upshift from wheel spin unless rolling speed or engine RPM warrants it).
            var underPower = input.WantThrottle >= 0.15;
            var upThreshold = underPower ? UpshiftPowerShare : UpshiftCoastShare;
            if ((!input.Slipping && peakShare >= upThreshold) || rpmShare >= UpshiftCoastShare || (rollingRpm * currentRatio * fixedRatio / maxRpm >= upThreshold))
            {
                var up = PickHigherGear(currentRatio, currentIdx, upshiftWheelRpm, fixedRatio, maxRpm, targetShare: 0.78);
                if (up >= 0)
                {
                    var nextProjected = upshiftWheelRpm * ladder[up].Ratio * fixedRatio / maxRpm;
                    if (nextProjected >= idleShare * 1.15 || peakShare >= UpshiftCoastShare)
                        return up;
                }
            }

            // 5. Normal downshift (under power when lugging, or when slowing down / braking).
            var downPowerThreshold = Math.Max(0.52, idleShare + 0.18);
            var downCoastThreshold = Math.Max(0.42, idleShare + 0.10);
            var wantPowerDown = input.WantThrottle >= 0.25 && peakShare <= downPowerThreshold;
            var wantCoastDown = input.WantThrottle < 0.25 && peakShare <= downCoastThreshold;
            if (wantPowerDown || wantCoastDown)
            {
                var ceiling = wantPowerDown ? DownshiftMaxProjectedShare : DownshiftCoastProjectedShare;
                var down = PickLowerGear(currentRatio, currentIdx, safeWheelRpm, fixedRatio, maxRpm, ceiling);
                if (down >= 0)
                {
                    isDownshift = true;
                    downCeiling = ceiling;
                    return down;
                }
            }

            return -1;
        }

        private int BestSafeGearForSpeed(double safeWheelRpm, double fixedRatio, double maxRpm, double maxProjectedShare)
        {
            // Lowest gear (highest ratio) whose projected RPM stays within the safe ceiling; -1 if none is safe.
            for (var i = 0; i < ladder.Length; i++)
            {
                var projected = safeWheelRpm * ladder[i].Ratio * fixedRatio / maxRpm;
                if (projected <= maxProjectedShare)
                    return i;
            }
            return -1;
        }

        private int PickHigherGear(double currentRatio, int currentIdx, double wheelRpm, double fixedRatio, double maxRpm, double targetShare)
        {
            var start = currentIdx >= 0 ? currentIdx + 1 : 0;
            var firstHigher = -1;
            for (var i = start; i < ladder.Length; i++)
            {
                if (ladder[i].Ratio >= currentRatio - 1e-6)
                    continue;
                if (firstHigher < 0)
                    firstHigher = i;
                var projected = wheelRpm * ladder[i].Ratio * fixedRatio / maxRpm;
                if (projected <= targetShare)
                    return i;
            }
            // Even top gear exceeds targetShare: pick the highest-speed gear (lowest ratio) available.
            for (var i = ladder.Length - 1; i >= start; i--)
            {
                if (ladder[i].Ratio < currentRatio - 1e-6)
                    return i;
            }
            return firstHigher;
        }

        private int PickLowerGear(double currentRatio, int currentIdx, double safeWheelRpm, double fixedRatio, double maxRpm, double maxProjectedShare)
        {
            var limit = currentIdx >= 0 ? currentIdx - 1 : ladder.Length - 1;
            var best = -1;
            for (var i = limit; i >= 0; i--)
            {
                if (ladder[i].Ratio <= currentRatio + 1e-6)
                    continue;
                var projected = safeWheelRpm * ladder[i].Ratio * fixedRatio / maxRpm;
                if (projected > maxProjectedShare)
                    break;
                best = i;
            }
            return best;
        }

        private int FindLadderIndex(int[] notches)
        {
            if (notches == null || notches.Length != boxRatios.Length)
                return -1;
            for (var i = 0; i < ladder.Length; i++)
            {
                if (NotchesEqual(notches, ladder[i].Notches))
                    return i;
            }
            return -1;
        }

        private static GearStep[] BuildLadder(double[][] boxes)
        {
            var all = new List<GearStep>();
            var current = new int[boxes.Length];
            Enumerate(boxes, 0, current, 1.0, all);
            if (all.Count <= 1)
                return all.ToArray();

            all.Sort((a, b) =>
            {
                var c = b.Ratio.CompareTo(a.Ratio);
                if (c != 0)
                    return c;
                for (var i = 0; i < a.Notches.Length; i++)
                {
                    var d = a.Notches[i].CompareTo(b.Notches[i]);
                    if (d != 0)
                        return d;
                }
                return 0;
            });

            var unique = new List<GearStep>(all.Count) { all[0] };
            for (var i = 1; i < all.Count; i++)
            {
                if (Math.Abs(all[i].Ratio - unique[unique.Count - 1].Ratio) > 1e-5)
                    unique.Add(all[i]);
            }

            if (boxes.Length == 1 || unique.Count <= 2)
                return unique.ToArray();

            var n = unique.Count;
            var bestCost = new double[n];
            var prev = new int[n];
            for (var i = 0; i < n; i++)
            {
                bestCost[i] = double.PositiveInfinity;
                prev[i] = -1;
            }
            bestCost[0] = 0;

            for (var i = 0; i < n; i++)
            {
                if (double.IsPositiveInfinity(bestCost[i]))
                    continue;
                for (var j = i + 1; j < n; j++)
                {
                    var step = unique[i].Ratio / unique[j].Ratio;
                    if (step < 1.02 || step > 1.85)
                        continue;
                    var mid = Midpoint(boxes, unique[i].Notches, unique[j].Notches);
                    if (mid > unique[i].Ratio * 1.02)
                        continue;
                    var moves = 0;
                    for (var k = 0; k < boxes.Length; k++)
                        if (unique[i].Notches[k] != unique[j].Notches[k])
                            moves++;
                    var diff = step - 1.35;
                    var cost = diff * diff * 10.0 + (moves - 1) * 0.5 + 0.25;
                    if (step < 1.20)
                        cost += (1.20 - step) * 20.0;
                    var total = bestCost[i] + cost;
                    if (total < bestCost[j])
                    {
                        bestCost[j] = total;
                        prev[j] = i;
                    }
                }
            }

            if (double.IsPositiveInfinity(bestCost[n - 1]))
                return unique.ToArray();

            var path = new List<GearStep>();
            for (var cur = n - 1; cur >= 0; cur = prev[cur])
                path.Add(unique[cur]);
            path.Reverse();
            return path.ToArray();
        }

        private static double Midpoint(double[][] boxes, int[] a, int[] b)
        {
            var ratio = 1.0;
            for (var i = 0; i < boxes.Length; i++)
                ratio *= 0.5 * (boxes[i][a[i]] + boxes[i][b[i]]);
            return ratio;
        }

        private static void Enumerate(double[][] boxes, int depth, int[] current, double ratio, List<GearStep> results)
        {
            if (depth == boxes.Length)
            {
                var copy = new int[boxes.Length];
                Array.Copy(current, copy, boxes.Length);
                results.Add(new GearStep(copy, ratio));
                return;
            }
            var gears = boxes[depth];
            for (var i = 0; i < gears.Length; i++)
            {
                if (gears[i] <= 0)
                    continue;
                current[depth] = i;
                Enumerate(boxes, depth + 1, current, ratio * gears[i], results);
            }
        }

        private static int ClampIndex(int index, int count) => index < 0 ? 0 : index >= count ? count - 1 : index;

        private static void CopyNotches(int[] src, int[] dst)
        {
            for (var i = 0; i < src.Length; i++)
                dst[i] = src[i];
        }

        private static bool NotchesEqual(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }
    }
}
