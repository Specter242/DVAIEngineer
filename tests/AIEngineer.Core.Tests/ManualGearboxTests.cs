using System;
using System.Linq;
using AIEngineer.Core.Driving;
using Xunit;

namespace AIEngineer.Core.Tests
{
    public class ManualGearboxTests
    {
        private static double[][] Dm3Boxes() => new[]
        {
            new[] { 5.0, 3.0, 2.0 },
            new[] { 4.0, 3.0, 1.5 },
        };

        private static double[][] Dm1uBoxes() => new[]
        {
            new[] { 0.0, 15.0, 10.6, 7.8, 5.8, 4.4, 3.4 },
        };

        [Fact]
        public void Dm3LadderPrunesAwkwardCrossingsToSevenCleanGears()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var ratios = box.Ladder.Select(g => g.Ratio).ToArray();
            Assert.Equal(new[] { 20.0, 15.0, 12.0, 9.0, 6.0, 4.5, 3.0 }, ratios);

            for (var i = 0; i < box.Ladder.Count - 1; i++)
            {
                var from = box.Ladder[i];
                var to = box.Ladder[i + 1];
                Assert.True(box.MidpointRatio(from.Notches, to.Notches) <= from.Ratio * 1.01,
                    $"Midpoint ratio spike between {from} and {to}");
            }
        }

        [Fact]
        public void Dm1uLadderSkipsNeutralAndKeepsAllSixDrivingGears()
        {
            var box = new ManualGearbox(Dm1uBoxes(), transitionTime: 1.0);
            Assert.Equal(1, box.BoxCount);
            var ratios = box.Ladder.Select(g => g.Ratio).ToArray();
            Assert.Equal(new[] { 15.0, 10.6, 7.8, 5.8, 4.4, 3.4 }, ratios);
            Assert.Equal(1, box.Ladder[0].Notches[0]);
            Assert.Equal(6, box.Ladder[box.Ladder.Count - 1].Notches[0]);
        }

        [Theory]
        [InlineData(0.003, 0.0)]
        [InlineData(0.0, 0.003)]
        public void PowerShiftInterlockRefusesTinyPositiveThrottleOrRetarderAndResetsZeroTimer(double residualThrottle, double residualDynamic)
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var notches = new[] { 0, 0 }; // 1-1 (20.0)

            // Enter Cutting.
            var o1 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 860,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 43,
                RollingWheelRpm = 43,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0.7,
                ActualDynamic = 0,
                WantThrottle = 0.7,
                Speed = 2.5,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, o1.Phase);
            Assert.False(o1.WriteGears);

            // Tiny positive reading (0.003, like GenericControl tail before < 0.001 snap):
            // even after multiple ticks (> CutSettleSeconds), MUST NOT write gears!
            for (var i = 0; i < 4; i++)
            {
                var hold = box.Update(new GearboxInput
                {
                    Dt = 0.2,
                    EngineRpm = 850,
                    IdleRpm = 300,
                    MaxRpm = 1000,
                    AbsWheelRpm = 43,
                    RollingWheelRpm = 43,
                    FixedRatio = 1,
                    CurrentActualRatio = 20.0,
                    ActualThrottle = residualThrottle,
                    ActualDynamic = residualDynamic,
                    WantThrottle = 0.7,
                    Speed = 2.5,
                    CurrentNotches = notches,
                });
                Assert.Equal(GearboxPhase.Cutting, hold.Phase);
                Assert.True(hold.CutPower);
                Assert.False(hold.WriteGears);
            }

            // First zero sample at 5 Hz (dt = 0.2 s) starts the settle timer; MUST NOT credit the
            // preceding powered interval and commit immediately!
            var firstZero = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 840,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 43,
                RollingWheelRpm = 43,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0.7,
                Speed = 2.5,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, firstZero.Phase);
            Assert.False(firstZero.WriteGears);

            // Second zero sample 0.2 s later (>= 0.15 s after first observed zero) commits levers.
            var commit = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 840,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 43,
                RollingWheelRpm = 43,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0.7,
                Speed = 2.5,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, commit.Phase);
            Assert.True(commit.CutPower);
            Assert.True(commit.WriteGears);
            Assert.Equal(new[] { 0, 1 }, commit.TargetNotches);
        }

        [Fact]
        public void IndependentBoxTransitionCurvesNeverSpikeShaftRpmViaTwoStageShift()
        {
            // DM3 3-2 (2*3 = 6.0) -> 2-3 (3*1.5 = 4.5) at 150 wheel RPM:
            // Simultaneous worst-case corner is 3*3 = 9.0 -> 1,350 RPM (over-rev!).
            // Simulate asymmetric box speeds: Box A fast (0.2 s), Box B slow (2.0 s).
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 2.0);
            var notches = new[] { 2, 1 }; // 3-2 (2.0 * 3.0 = 6.0)
            double rA = 2.0, rB = 3.0;
            double startA = 2.0, startB = 3.0;
            double timerA = 0, timerB = 0;
            const double durA = 0.2, durB = 2.0;
            const double wheelRpm = 150.0; // 150 * 6 = 900 RPM (triggers upshift)
            double peakInstantRpm = 0;
            int powerShifts = 0;
            double actualThrottle = 0.6;
            const double dt = 0.1;

            for (var step = 0; step < 60; step++)
            {
                var actualRatio = rA * rB;
                var engineRpm = Math.Max(300, wheelRpm * actualRatio);
                peakInstantRpm = Math.Max(peakInstantRpm, engineRpm);
                var changing = timerA > 0 || timerB > 0;

                var cmd = box.Update(new GearboxInput
                {
                    Dt = dt,
                    EngineRpm = engineRpm,
                    IdleRpm = 300,
                    MaxRpm = 1000,
                    AbsWheelRpm = wheelRpm,
                    RollingWheelRpm = wheelRpm,
                    FixedRatio = 1.0,
                    CurrentActualRatio = actualRatio,
                    ActualThrottle = actualThrottle,
                    ActualDynamic = 0,
                    WantThrottle = 0.6,
                    Speed = wheelRpm / 60.0 * 2 * Math.PI * 0.55,
                    GearChanging = changing,
                    CurrentNotches = notches,
                });

                if (cmd.WriteGears)
                {
                    if (cmd.TargetNotches[0] != notches[0])
                    {
                        if (actualThrottle > 0)
                            powerShifts++;
                        startA = rA;
                        notches[0] = cmd.TargetNotches[0];
                        timerA = durA;
                    }
                    if (cmd.TargetNotches[1] != notches[1])
                    {
                        if (actualThrottle > 0)
                            powerShifts++;
                        startB = rB;
                        notches[1] = cmd.TargetNotches[1];
                        timerB = durB;
                    }
                }

                actualThrottle = cmd.CutPower ? 0 : 0.6 * cmd.ThrottleScale;

                if (timerA > 0)
                {
                    timerA = Math.Max(0, timerA - dt);
                    var destA = Dm3Boxes()[0][notches[0]];
                    rA = startA + (destA - startA) * (1.0 - timerA / durA);
                }
                if (timerB > 0)
                {
                    timerB = Math.Max(0, timerB - dt);
                    var destB = Dm3Boxes()[1][notches[1]];
                    rB = startB + (destB - startB) * (1.0 - timerB / durB);
                }
            }

            Assert.Equal(0, powerShifts);
            // Must land in 2-3 (4.5) without EVER exceeding the starting 900 RPM!
            Assert.Equal(new[] { 1, 2 }, notches);
            Assert.Equal(GearboxPhase.Ready, box.Phase);
            Assert.True(peakInstantRpm <= 905.0, $"Two-box shift spiked to {peakInstantRpm:F0} RPM (expected <= 900)");
        }

        [Fact]
        public void ClosedLoopDm3AccelerationAndBrakingWithIndependentBoxesHasZeroPowerShiftsAndZeroOverRev()
        {
            var boxesDef = Dm3Boxes();
            var box = new ManualGearbox(boxesDef, transitionTime: 1.0);
            var notches = new[] { 0, 0 };
            double rA = boxesDef[0][0], rB = boxesDef[1][0];
            double startA = rA, startB = rB;
            double timerA = 0, timerB = 0;
            double speed = 0.0;
            const double wheelRadius = 0.55;
            double engineRpm = 300.0;
            double actualThrottle = 0.0;
            double actualDynamic = 0.0;
            int shifts = 0;
            int powerShifts = 0;
            double maxRpmSeen = 0.0;
            int highestGearIdx = 0;

            const double dt = 0.2;
            for (var step = 0; step < 700; step++)
            {
                var braking = step >= 480;
                var wantThrottle = braking ? 0.0 : (speed < 16.0 ? 0.85 : 0.2);
                var wantDynamic = braking && speed > 0.5 ? 0.7 : 0.0;
                var wheelRpm = speed / (2.0 * Math.PI * wheelRadius) * 60.0;
                var gearChanging = timerA > 0 || timerB > 0;
                var actualRatio = rA * rB;

                var cmd = box.Update(new GearboxInput
                {
                    Dt = dt,
                    EngineRpm = engineRpm,
                    IdleRpm = 300,
                    MaxRpm = 1000,
                    AbsWheelRpm = wheelRpm,
                    RollingWheelRpm = wheelRpm,
                    FixedRatio = 1.0,
                    CurrentActualRatio = actualRatio,
                    ActualThrottle = actualThrottle,
                    ActualDynamic = actualDynamic,
                    WantThrottle = wantThrottle,
                    WantDynamic = wantDynamic,
                    Speed = speed,
                    Standing = speed < 0.1,
                    Slipping = false,
                    GearChanging = gearChanging,
                    CurrentNotches = notches,
                });

                if (cmd.WriteGears)
                {
                    var changed = false;
                    if (cmd.TargetNotches[0] != notches[0])
                    {
                        if (engineRpm > 0 && (actualThrottle > 0 || actualDynamic > 0))
                            powerShifts++;
                        startA = rA;
                        notches[0] = cmd.TargetNotches[0];
                        timerA = 1.0;
                        changed = true;
                    }
                    if (cmd.TargetNotches[1] != notches[1])
                    {
                        if (engineRpm > 0 && (actualThrottle > 0 || actualDynamic > 0))
                            powerShifts++;
                        startB = rB;
                        notches[1] = cmd.TargetNotches[1];
                        timerB = 1.0;
                        changed = true;
                    }
                    if (changed)
                    {
                        shifts++;
                        for (var k = 0; k < box.Ladder.Count; k++)
                            if (box.Ladder[k].Notches[0] == notches[0] && box.Ladder[k].Notches[1] == notches[1])
                                highestGearIdx = Math.Max(highestGearIdx, k);
                    }
                }

                actualThrottle = cmd.CutPower ? 0.0 : wantThrottle * cmd.ThrottleScale;
                actualDynamic = cmd.CutPower ? 0.0 : wantDynamic;

                if (timerA > 0)
                {
                    timerA = Math.Max(0, timerA - dt);
                    rA = startA + (boxesDef[0][notches[0]] - startA) * (1.0 - timerA / 1.0);
                }
                if (timerB > 0)
                {
                    timerB = Math.Max(0, timerB - dt);
                    rB = startB + (boxesDef[1][notches[1]] - startB) * (1.0 - timerB / 1.0);
                }

                var ratio = rA * rB;
                var drivenRpm = wheelRpm * ratio;
                var targetRpm = Math.Max(300.0, Math.Max(drivenRpm, 300.0 + actualThrottle * 650.0));
                engineRpm += (targetRpm - engineRpm) * Math.Min(1.0, dt / 0.4);
                maxRpmSeen = Math.Max(maxRpmSeen, engineRpm);

                var accel = braking
                    ? -(0.45 + 0.15 * actualDynamic)
                    : (actualThrottle * 0.04 * Math.Min(ratio, 20.0) * (1.0 - Math.Max(0, (engineRpm - 920) / 100.0)) - 0.015);
                speed = Math.Max(0, speed + accel * dt);
            }

            Assert.Equal(0, powerShifts);
            Assert.True(maxRpmSeen < 1000.0, $"Engine over-revved to {maxRpmSeen:F0} RPM");
            Assert.True(highestGearIdx >= 5, $"Expected to reach top gears (index >= 5), only reached {highestGearIdx}");
            Assert.True(shifts >= 6, $"Expected upshifts and downshifts, saw {shifts}");
            Assert.Equal(new[] { 0, 0 }, notches);
        }

        [Fact]
        public void LockedWheelSlideDoesNotMoneyShiftAndRevalidatesBeforeCommit()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var topGear = new[] { 2, 2 }; // 3-3 (3.0)

            // Braking with locked wheels: measured AbsWheelRpm = 0, but vehicle is rolling at 180 RPM (~37 km/h).
            // Must NOT shift down to 1-1!
            var slide = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 350,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 0,
                RollingWheelRpm = 180,
                FixedRatio = 1,
                CurrentActualRatio = 3.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0,
                Speed = 10.4,
                CurrentNotches = topGear,
            });
            Assert.Equal(GearboxPhase.Ready, slide.Phase);
            Assert.False(slide.WriteGears);

            // Start a valid downshift at 100 RPM (3-3 -> 3-2 = 600 RPM), then speed rises to 180 RPM during Cutting:
            // revalidation before commit must abort instead of money-shifting into 3-2 (1,080 RPM)!
            var startDown = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 360,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 100,
                RollingWheelRpm = 100,
                FixedRatio = 1,
                CurrentActualRatio = 3.0,
                ActualThrottle = 0,
                ActualDynamic = 0.5,
                WantThrottle = 0,
                Speed = 5.8,
                CurrentNotches = topGear,
            });
            Assert.Equal(GearboxPhase.Cutting, startDown.Phase);

            var revalidated = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 540,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 180,
                RollingWheelRpm = 180,
                FixedRatio = 1,
                CurrentActualRatio = 3.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0,
                Speed = 10.4,
                CurrentNotches = topGear,
            });
            // First zero sample starts zero timer; second zero sample runs pre-commit revalidation and aborts.
            Assert.Equal(GearboxPhase.Cutting, revalidated.Phase);
            var revalidated2 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 540,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 180,
                RollingWheelRpm = 180,
                FixedRatio = 1,
                CurrentActualRatio = 3.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0,
                Speed = 10.4,
                CurrentNotches = topGear,
            });
            Assert.Equal(GearboxPhase.Ready, revalidated2.Phase);
            Assert.False(revalidated2.WriteGears);
        }

        [Fact]
        public void NeutralRefusesOverspeedEngagementAndReportsLowerSafeWheelRpmLimit()
        {
            var box = new ManualGearbox(Dm1uBoxes(), transitionTime: 1.0);
            var neutral = new[] { 0 };

            // Rolling in neutral at 700 wheel RPM: even top gear (3.4) projects 2,380 RPM > 2,200 max!
            var overspeed = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 700,
                IdleRpm = 700,
                MaxRpm = 2200,
                AbsWheelRpm = 700,
                RollingWheelRpm = 700,
                FixedRatio = 1,
                CurrentActualRatio = 0,
                ActualThrottle = 0,
                WantThrottle = 0.5,
                Speed = 30.0,
                CurrentNotches = neutral,
            });
            Assert.Equal(GearboxPhase.Ready, overspeed.Phase);
            Assert.False(overspeed.WriteGears);

            // SafeWheelRpmLimit in neutral is strictly lower than top-gear cruise limit so Engineer brakes down.
            var neutralCap = box.SafeWheelRpmLimit(2200, 1.0, inNeutral: true);
            var gearCap = box.SafeWheelRpmLimit(2200, 1.0, inNeutral: false);
            Assert.True(neutralCap > 0 && neutralCap < gearCap);
            Assert.True(neutralCap * 3.4 <= 2200 * ManualGearbox.DownshiftMaxProjectedShare);

            // Once slowed to neutralCap, neutral safely engages top gear (gear 6, ratio 3.4).
            var o1 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 700,
                IdleRpm = 700,
                MaxRpm = 2200,
                AbsWheelRpm = neutralCap,
                RollingWheelRpm = neutralCap,
                FixedRatio = 1,
                CurrentActualRatio = 0,
                ActualThrottle = 0,
                WantThrottle = 0.5,
                Speed = 16.0,
                CurrentNotches = neutral,
            });
            Assert.Equal(GearboxPhase.Cutting, o1.Phase);

            var o2 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 700,
                IdleRpm = 700,
                MaxRpm = 2200,
                AbsWheelRpm = neutralCap,
                RollingWheelRpm = neutralCap,
                FixedRatio = 1,
                CurrentActualRatio = 0,
                ActualThrottle = 0,
                WantThrottle = 0.5,
                Speed = 16.0,
                CurrentNotches = neutral,
            });
            Assert.Equal(GearboxPhase.Cutting, o2.Phase);
            var o3 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 700,
                IdleRpm = 700,
                MaxRpm = 2200,
                AbsWheelRpm = neutralCap,
                RollingWheelRpm = neutralCap,
                FixedRatio = 1,
                CurrentActualRatio = 0,
                ActualThrottle = 0,
                WantThrottle = 0.5,
                Speed = 16.0,
                CurrentNotches = neutral,
            });
            Assert.Equal(GearboxPhase.Shifting, o3.Phase);
            Assert.True(o3.WriteGears);
            Assert.Equal(new[] { 6 }, o3.TargetNotches);
        }

        [Fact]
        public void UnconfirmedShiftTimeoutHoldsPowerCutInFaultedUntilSimConfirms()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 0.5);
            var oldNotches = new[] { 0, 0 }; // 1-1 (20.0)

            // Trigger shift 1-1 -> 1-2 (enter Cutting, first zero sample, then commit after CutSettleSeconds).
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 880, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1, CurrentActualRatio = 20.0,
                ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5, CurrentNotches = oldNotches,
            });
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 880, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1, CurrentActualRatio = 20.0,
                ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5, CurrentNotches = oldNotches,
            });
            var commit = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 880, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1, CurrentActualRatio = 20.0,
                ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5, CurrentNotches = oldNotches,
            });
            Assert.Equal(GearboxPhase.Shifting, commit.Phase);

            // Sim never acknowledges the gear command (still reports 1-1 / ratio 20.0, GearChanging = false).
            // Must NOT falsely complete after 0.25 s, and on timeout must enter Faulted with CutPower = true!
            GearboxOutput last = commit;
            for (var i = 0; i < 12; i++)
            {
                last = box.Update(new GearboxInput
                {
                    Dt = 0.25, EngineRpm = 800, IdleRpm = 300, MaxRpm = 1000,
                    AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1, CurrentActualRatio = 20.0,
                    ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5, GearChanging = false, CurrentNotches = oldNotches,
                });
                Assert.True(last.CutPower);
            }
            Assert.Equal(GearboxPhase.Faulted, last.Phase);
            Assert.True(last.ShiftFailed);
            Assert.True(last.CutPower);

            // Once sim finally consumes the command and confirms 1-2 / ratio 15.0, recovers to Ready.
            var recovered = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 660, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1, CurrentActualRatio = 15.0,
                ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5, GearChanging = false, CurrentNotches = new[] { 0, 1 },
            });
            Assert.Equal(GearboxPhase.Ready, recovered.Phase);
            Assert.False(recovered.CutPower);
            Assert.False(recovered.ShiftFailed);
        }

        [Fact]
        public void DownhillCoastingEmergencyUpshiftBypassesCooldownAndCutsRetarder()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var notches = new[] { 0, 0 }; // 1-1 (20.0)

            var o1 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 930,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 47,
                RollingWheelRpm = 47,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0,
                ActualDynamic = 0.8,
                WantThrottle = 0,
                WantDynamic = 0.8,
                Speed = 2.7,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, o1.Phase);
            Assert.True(o1.CutPower);
            Assert.False(o1.WriteGears);

            var o2 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 930,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 47,
                RollingWheelRpm = 47,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0,
                WantDynamic = 0.8,
                Speed = 2.7,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, o2.Phase);

            var o3 = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 930,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 47,
                RollingWheelRpm = 47,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0,
                ActualDynamic = 0,
                WantThrottle = 0,
                WantDynamic = 0.8,
                Speed = 2.7,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, o3.Phase);
            Assert.True(o3.WriteGears);
            Assert.Equal(new[] { 0, 1 }, o3.TargetNotches);
        }

        [Fact]
        public void WheelSlipSuppressesBogusUpshift()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var notches = new[] { 0, 0 };
            var o = box.Update(new GearboxInput
            {
                Dt = 0.2,
                EngineRpm = 650,
                IdleRpm = 300,
                MaxRpm = 1000,
                AbsWheelRpm = 60,
                RollingWheelRpm = 18,
                FixedRatio = 1,
                CurrentActualRatio = 20.0,
                ActualThrottle = 0.5,
                WantThrottle = 0.5,
                Speed = 1.0,
                Slipping = true,
                CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Ready, o.Phase);
            Assert.False(o.CutPower);
        }

        [Fact]
        public void GradeStartHoldsTrainBrakeWhileGearboxCutsPower()
        {
            var ctrl = new SpeedController();
            var caps = new ControlCapabilities { HasTrainBrake = true, SlowAir = true };

            // Hold stopped on a 1.5% grade first so airSet is applied.
            ctrl.Held(caps, firm: true, speed: 0, grade: 0.015);

            // Now try to start uphill while PowerCut is true (e.g. DM1U engaging from neutral or shifting to 1st):
            // must keep train brake and loco brake firmly applied for many ticks instead of releasing prematurely!
            for (var i = 0; i < 30; i++)
            {
                var outp = ctrl.Update(new ControlInput
                {
                    Dt = 0.2,
                    Speed = 0,
                    Target = 8,
                    ToStop = 500,
                    BrakesDragging = true,
                    Uphill = 0.015,
                    PowerCut = true,
                }, caps);
                Assert.True(outp.TrainBrake > 0.3, $"Train brake released while PowerCut on tick {i}");
                Assert.Equal(1.0, outp.LocoBrake);
                Assert.True(outp.Throttle >= 0.1, "Must still signal demand so neutral gearbox knows to engage");
                Assert.True(ctrl.TakingUpPower);
            }
        }

        [Fact]
        public void LightEngineStandingOnGradeWithPowerCutHoldsIndependentBrake()
        {
            var ctrl = new SpeedController();
            var caps = new ControlCapabilities { HasTrainBrake = false, SlowAir = false };

            // Light DM1U standing on a 1.5% grade, air ready (BrakesDragging = false), gearbox engaging from neutral (PowerCut = true):
            // independent brake must stay at 1.0 until PowerCut clears while signaling throttle demand >= 0.1.
            ctrl.Held(caps, firm: true, speed: 0, grade: 0.015);
            for (var i = 0; i < 15; i++)
            {
                var outp = ctrl.Update(new ControlInput
                {
                    Dt = 0.2,
                    Speed = 0,
                    Target = 8,
                    ToStop = 500,
                    BrakesDragging = false,
                    Uphill = 0.015,
                    PowerCut = true,
                }, caps);
                Assert.Equal(1.0, outp.LocoBrake);
                Assert.True(outp.Throttle >= 0.1);
            }
        }

        [Fact]
        public void TwoBoxShiftOutOfNeutralStagesReducingBoxFirstAndConfirmsPerBoxRatio()
        {
            // Modded two-box: Box 0 = [0 (neutral), 3], Box 1 = [4, 1], wheelRpm = 200, maxRpm = 1000.
            // Engaging [0, 0] -> [1, 1] projects 600 RPM, but moving both simultaneously risks [1, 0] = 2,400 RPM!
            var boxes = new[] { new[] { 0.0, 3.0 }, new[] { 4.0, 1.0 } };
            var box = new ManualGearbox(boxes, transitionTime: 1.0);
            var notches = new[] { 0, 0 };
            var boxRatios = new[] { 0.0, 4.0 };

            // Enter Cutting, then 2 zero samples -> Stage 1 MUST move ONLY Box 1 ([0, 1]), keeping Box 0 neutral!
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = boxRatios,
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = boxRatios,
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            var stage1 = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = boxRatios,
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, stage1.Phase);
            Assert.True(stage1.WriteGears);
            Assert.Equal(new[] { 0, 1 }, stage1.TargetNotches);

            // While Box 1 has moved to notch 1 but its ratio is still transitioning (e.g. 2.5, not 1.0),
            // Stage 2 MUST NOT start yet (even though combined ratio 0*2.5 == 0)!
            notches = new[] { 0, 1 };
            var midStage1 = box.Update(new GearboxInput
            {
                Dt = 0.4, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 2.5 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, midStage1.Phase);
            Assert.Equal(new[] { 0, 1 }, midStage1.TargetNotches);

            // Once Box 1 confirms ratio 1.0, Stage 2 engages Box 0 -> [1, 1] (3*1 = 3.0 -> 600 RPM, zero spike!).
            var stage2 = box.Update(new GearboxInput
            {
                Dt = 0.4, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, stage2.Phase);
            Assert.True(stage2.WriteGears);
            Assert.Equal(new[] { 1, 1 }, stage2.TargetNotches);

            // Confirm Stage 2 -> Ready!
            var done = box.Update(new GearboxInput
            {
                Dt = 0.5, EngineRpm = 600, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 3.0, CurrentBoxRatios = new[] { 3.0, 1.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, GearChanging = false, CurrentNotches = new[] { 1, 1 },
            });
            Assert.Equal(GearboxPhase.Ready, done.Phase);
            Assert.False(done.CutPower);
        }

        [Fact]
        public void TakeoverDuringPlayerInitiatedShiftWaitsForBoxRatiosToSettleBeforeCommitting()
        {
            // Box 0 [0, 3] is neutral (notch 0, ratio 0); Box 1 [4, 1] was just shifted by the player
            // to notch 1, so notch reads 1 while its actual ratio is still near 4.0.
            // At 200 wheel RPM (1,000 max RPM), engaging Box 0 before Box 1 reaches 1.0 would spike to 2,400 RPM!
            var boxes = new[]
            {
                new[] { 0.0, 3.0 },
                new[] { 4.0, 1.0 },
            };
            var box = new ManualGearbox(boxes, transitionTime: 1.0);
            var notches = new[] { 0, 1 };

            foreach (var r1 in new[] { 3.8, 2.6, 1.5 })
            {
                var wait = box.Update(new GearboxInput
                {
                    Dt = 0.25, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                    AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                    CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, r1 },
                    ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5,
                    GearChanging = true, CurrentNotches = notches,
                });
                Assert.True(wait.CutPower);
                Assert.False(wait.WriteGears);
            }

            // Even if GearChanging clears slightly early while ratio is still 1.4, must still wait.
            var unsettled = box.Update(new GearboxInput
            {
                Dt = 0.25, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.4 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.True(unsettled.CutPower);
            Assert.False(unsettled.WriteGears);

            // Once Box 1 has actually settled to 1.0, plan [1, 1], settle exact zero, then commit safely at 600 RPM.
            var startCut = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, startCut.Phase);
            Assert.False(startCut.WriteGears);

            var z1 = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, z1.Phase);
            Assert.False(z1.WriteGears);

            var commit = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, commit.Phase);
            Assert.True(commit.WriteGears);
            Assert.Equal(new[] { 1, 1 }, commit.TargetNotches);
        }

        [Fact]
        public void StandingGradeStartInHigherGearSignalsPowerCutBeforeFirstShiftTickAndHoldsBrakes()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var higherNotches = new[] { 1, 0 }; // 2-1 (ratio 12.0), settled higher gear
            var firstNotches = new[] { 0, 0 };  // 1-1 (ratio 20.0)

            Assert.True(box.WouldShiftAtStand(higherNotches, speed: 0, standing: true, safeWheelRpm: 0, fixedRatio: 1, maxRpm: 1000));
            Assert.False(box.WouldShiftAtStand(firstNotches, speed: 0, standing: true, safeWheelRpm: 0, fixedRatio: 1, maxRpm: 1000));

            // Tick 1 on a 1.5% uphill grade with air ready (BrakesDragging = false) and higher gear settled:
            // PowerCut is already true from WouldShiftAtStand, so SpeedController keeps brakes held on Tick 1.
            var ctrl = new SpeedController();
            var caps = new ControlCapabilities { HasTrainBrake = false, SlowAir = false };
            var out1 = ctrl.Update(new ControlInput
            {
                Dt = 0.2,
                Speed = 0,
                Target = 5.0,
                ToStop = 500,
                Uphill = 0.015,
                BrakesDragging = false,
                PowerCut = box.WouldShiftAtStand(higherNotches, speed: 0, standing: true, safeWheelRpm: 0, fixedRatio: 1, maxRpm: 1000),
            }, caps);
            Assert.Equal(1.0, out1.LocoBrake);
            Assert.True(out1.Throttle >= 0.1);

            // Gearbox immediately enters Cutting targeting 1st gear [0, 0] on the same tick.
            var gear1 = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 0, RollingWheelRpm = 0, FixedRatio = 1,
                CurrentActualRatio = 12.0, CurrentBoxRatios = new[] { 3.0, 4.0 },
                ActualThrottle = 0, WantThrottle = out1.Throttle, Speed = 0, Standing = true,
                CurrentNotches = higherNotches,
            });
            Assert.Equal(GearboxPhase.Cutting, gear1.Phase);
            Assert.True(gear1.CutPower);
            Assert.Equal(firstNotches, gear1.TargetNotches);

            // Consist with train brake on a 1.5% grade also keeps train brake applied on Tick 1.
            var ctrlConsist = new SpeedController();
            var capsConsist = new ControlCapabilities { HasTrainBrake = true, SlowAir = false };
            var outConsist = ctrlConsist.Update(new ControlInput
            {
                Dt = 0.2,
                Speed = 0,
                Target = 5.0,
                ToStop = 500,
                Uphill = 0.015,
                BrakesDragging = false,
                PowerCut = true,
            }, capsConsist);
            Assert.Equal(1.0, outConsist.LocoBrake);
            Assert.Equal(1.0, outConsist.TrainBrake);
            Assert.True(outConsist.Throttle >= 0.1);
        }

        [Fact]
        public void CuttingTimeoutWhileExternalShiftUnsettledKeepsPowerCutUntilSettled()
        {
            var box = new ManualGearbox(Dm3Boxes(), transitionTime: 1.0);
            var startNotches = new[] { 0, 0 }; // 1-1 (20.0)

            // Enter Cutting normally from settled 1-1.
            var cut = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 880, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1,
                CurrentActualRatio = 20.0, CurrentBoxRatios = new[] { 5.0, 4.0 },
                ActualThrottle = 0.5, WantThrottle = 0.7, Speed = 2.5,
                CurrentNotches = startNotches,
            });
            Assert.Equal(GearboxPhase.Cutting, cut.Phase);
            Assert.True(cut.CutPower);

            // External shift starts during Cutting (Box A moving toward notch 1, ratio unsettled)
            // and persists well past maxCutWait (transitionTime + 2.0 = 3.0 s).
            // Power MUST remain cut on the timeout tick and every tick thereafter until settled!
            var shiftedNotches = new[] { 1, 0 }; // 2-1 (12.0)
            var sawTimeoutToReady = false;
            for (var i = 0; i < 20; i++)
            {
                var tick = box.Update(new GearboxInput
                {
                    Dt = 0.25, EngineRpm = 700, IdleRpm = 300, MaxRpm = 1000,
                    AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1,
                    CurrentActualRatio = 14.0, CurrentBoxRatios = new[] { 3.5, 4.0 },
                    ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5,
                    GearChanging = true, CurrentNotches = shiftedNotches,
                });
                Assert.True(tick.CutPower, $"Tick {i} restored power while external shift was still unsettled");
                Assert.False(tick.WriteGears);
                if (tick.Phase == GearboxPhase.Ready)
                    sawTimeoutToReady = true;
            }
            Assert.True(sawTimeoutToReady, "Expected Cutting timeout to return to Ready while keeping CutPower = true");

            // Once the external shift settles at 2-1 (12.0), Ready restores power cleanly.
            var settled = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 530, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 44, RollingWheelRpm = 44, FixedRatio = 1,
                CurrentActualRatio = 12.0, CurrentBoxRatios = new[] { 3.0, 4.0 },
                ActualThrottle = 0, WantThrottle = 0.7, Speed = 2.5,
                GearChanging = false, CurrentNotches = shiftedNotches,
            });
            Assert.Equal(GearboxPhase.Ready, settled.Phase);
            Assert.False(settled.CutPower);
        }

        [Fact]
        public void StageTwoRequiresFullZeroDwellAfterTransientPositiveControlDuringStageOne()
        {
            var boxes = new[]
            {
                new[] { 0.0, 3.0 },
                new[] { 4.0, 1.0 },
            };
            var box = new ManualGearbox(boxes, transitionTime: 1.0);
            var notches = new[] { 0, 0 };

            // Plan [0,0] -> [1,1] at 200 wheel RPM (staged: Stage 1 = [0,1], Stage 2 = [1,1]).
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 4.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 4.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            var stage1 = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 4.0 },
                ActualThrottle = 0, WantThrottle = 0.5, Speed = 11.5, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, stage1.Phase);
            Assert.Equal(new[] { 0, 1 }, stage1.TargetNotches);

            // During Stage 1 transition, a retarder reader transiently reads positive (0.05).
            notches = new[] { 0, 1 };
            var blip = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 2.5 },
                ActualThrottle = 0, ActualDynamic = 0.05, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = true, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, blip.Phase);

            // On the very next tick (first zero sample back), Stage 1 confirms [0, 1] at ratio [0, 1.0].
            // MUST NOT immediately write Stage 2 [1, 1] on the first zero sample!
            var stage1Done = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, ActualDynamic = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Cutting, stage1Done.Phase);
            Assert.True(stage1Done.CutPower);
            Assert.False(stage1Done.WriteGears);

            // Second consecutive zero sample 0.2 s later (>= CutSettleSeconds) now commits Stage 2 [1, 1].
            var stage2 = box.Update(new GearboxInput
            {
                Dt = 0.2, EngineRpm = 300, IdleRpm = 300, MaxRpm = 1000,
                AbsWheelRpm = 200, RollingWheelRpm = 200, FixedRatio = 1,
                CurrentActualRatio = 0, CurrentBoxRatios = new[] { 0.0, 1.0 },
                ActualThrottle = 0, ActualDynamic = 0, WantThrottle = 0.5, Speed = 11.5,
                GearChanging = false, CurrentNotches = notches,
            });
            Assert.Equal(GearboxPhase.Shifting, stage2.Phase);
            Assert.True(stage2.WriteGears);
            Assert.Equal(new[] { 1, 1 }, stage2.TargetNotches);
        }

        [Fact]
        public void StopToZeroWithDynamicBrakeAppliesFrictionTrainBrakeAtLowSpeed()
        {
            // DM3 + 1 hopper rolling at 3.1 km/h (0.86 m/s) with Road 0 km/h (Target = 0):
            // Engine retarder at idle cannot finish the stop; friction train brake must apply.
            var ctrl = new SpeedController();
            var caps = new ControlCapabilities { HasTrainBrake = true, HasDynamicBrake = true, SlowAir = false };
            var cmd = ctrl.Update(new ControlInput
            {
                Dt = 0.2,
                Speed = 0.86,
                Target = 0,
                ToStop = double.PositiveInfinity,
                Halt = true,
            }, caps);
            Assert.True(cmd.TrainBrake >= 0.25, $"Expected friction train brake >= 0.25 to finish stop from 3.1 km/h, got {cmd.TrainBrake:F3}");
        }
    }
}
