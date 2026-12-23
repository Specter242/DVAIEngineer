using System;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using DV.ThingTypes;
using LocoSim.Implementations;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>Per-tick telemetry for a helper locomotive and its own MU group (never the lead).</summary>
    internal struct HelperTelemetry
    {
        public bool EngineRunning;
        public bool FuseOff;
        public bool GearboxFaulted;
        public bool PowerCut;
        public double DrivetrainMaxSpeed;
        public double MotorHeat;
        public double AmpsShare;
        public bool Slipping;
        public double SlipLevel;
        public double GripShare;
        public double UnsandedGripShare;
        public double RailAdhesion;
        public double? SandLevel;
    }

    internal sealed class Helper
    {
        private readonly Session session;
        private readonly WhistleReader ear = new WhistleReader();
        private readonly HelperController controller = new HelperController();
        private readonly DV.Simulation.Controllers.OverridableBaseControl leadThrottle, leadReverser, leadDynamicBrake;
        private readonly WhistleSound leadWhistle;
        private readonly DV.Simulation.Controllers.HornControl ownWhistle;
        private readonly bool leadIsSteam;
        // The way it works, relative to the lead (true: the lead's forward); null while it waits.
        private bool? workAhead;
        internal bool AwaitingSignal => !workAhead.HasValue;
        private bool lastAhead = true;
        private readonly bool sameWay;
        private float answerFrom = -1;
        private bool heardGo;

        public Helper(Session session, TrainCar lead)
        {
            this.session = session;
            Lead = lead;
            var overrider = lead.SimController?.controlsOverrider;
            leadThrottle = overrider?.Throttle;
            leadReverser = overrider?.Reverser;
            leadDynamicBrake = overrider?.DynamicBrake;
            leadWhistle = new WhistleSound(lead);
            ownWhistle = session.Loco.SimController?.controlsOverrider?.Horn;
            sameWay = Vector3.Dot(session.Loco.transform.forward, lead.transform.forward) > 0;
            leadIsSteam = IsSteamLoco(lead);
        }

        private static bool IsSteamLoco(TrainCar car)
        {
            if (car == null)
                return false;
            if (CarTypes.IsSteamLocomotive(car.carLivery))
                return true;
            var flow = car.SimController?.simFlow;
            return flow != null && flow.OrderedSimComps.OfType<ReciprocatingSteamEngine>().Any();
        }

        public TrainCar Lead { get; }

        /// <summary>Whether the lead exposes throttle and reverser levers we can read.</summary>
        public bool HasLevers => leadThrottle != null && leadReverser != null;

        /// <summary>Whether the lead has a whistle or horn sound/port/control we can hear.</summary>
        public bool HasWhistle => leadWhistle.Usable;

        /// <summary>Whether it can be a helper: a lead with a whistle/horn and levers to read.</summary>
        public bool Usable => HasLevers && HasWhistle;

        /// <summary>What the lead's whistle/horn is heard from, for the log.</summary>
        public string HeardFrom => leadWhistle.Source;

        public string Status { get; private set; } = "Helper: waiting for two long";

        /// <summary>Each frame: the lead's whistle heard, and the answer blown.</summary>
        public void Listen(float now)
        {
            if (Lead == null)
                return;
            ear.Timing = Main.Settings != null ? Main.Settings.Whistle : WhistleTiming.Default;
            var signal = ear.Feed(now, leadWhistle.Level(now));
            if (signal.HasValue)
                Heard(signal.Value, now);
            Answer(now);
        }

        /// <summary>
        /// How hard a whistle sounds, 0 to 1, as the game's horn reads its
        /// lever: one neutral at 0 sounds as it is pulled; any other rests at
        /// 0.5 and sounds toward either end (Set(1) blows it, Set(0) rests it).
        /// </summary>
        internal static float Sounding(DV.Simulation.Controllers.HornControl whistle) =>
            whistle == null ? 0f : whistle.neutralAt0 ? whistle.Value : Mathf.Abs(whistle.Value * 2f - 1f);

        private void Heard(WhistleSignal signal, float now)
        {
            if (Main.Settings == null || Main.Settings.LogWhistle)
                Main.Log($"helper {session.Name}: heard {ear.Heard} ({signal}) from {leadWhistle.Source}; loudness every 0.1 s, %: {ear.Trace}");
            var standing = Math.Abs(session.HasState ? session.State.SpeedTowardA : 0) < Engineer.StandingSpeed;
            string said;
            var reverser = leadReverser.Value;
            bool? leadWay = reverser > 0.55f ? true : reverser < 0.45f ? false : (bool?)null;
            switch (signal)
            {
                case WhistleSignal.Go:
                    workAhead = leadWay ?? lastAhead;
                    lastAhead = workAhead.Value;
                    heardGo = true;
                    said = $"two long: releasing, working {Way(workAhead.Value)} with you";
                    break;
                case WhistleSignal.Back when standing:
                    workAhead = !lastAhead;
                    lastAhead = workAhead.Value;
                    heardGo = true;
                    said = $"three short: set back, working {Way(workAhead.Value)} with you";
                    break;
                case WhistleSignal.Back:
                    said = "three short, but we're moving: stop first (one short)";
                    break;
                case WhistleSignal.Stop:
                    workAhead = null;
                    said = "one short: shut off, brake applied";
                    break;
                case WhistleSignal.Acknowledge:
                    return;
                default:
                    var t = ear.Timing;
                    Main.Notify($"AI engineer: helper {session.Name} heard {ear.Heard}: no signal it knows. Two long go, one short stop, three short (standing) back up; " +
                        $"a short is {t.Shortest:0.##} to {t.ShortestLong:0.##} s, a long {t.ShortestLong:0.##} s or more.");
                    return;
            }
            Main.Notify($"AI engineer: helper {session.Name}: {said}.");
            Main.Log($"helper {session.Name}: {said}");
            // Two short back, in a moment.
            answerFrom = now + 0.6f;
        }

        private const float AnswerBlast = 0.7f, AnswerGap = 0.6f;

        /// <summary>
        /// Two short blasts on its own whistle/horn, 0.7 s each and 0.6 s apart,
        /// set every frame so a cord that springs back can't cut one short.
        /// </summary>
        private void Answer(float now)
        {
            if (answerFrom < 0 || ownWhistle == null)
                return;
            var t = now - answerFrom;
            if (t < 0)
                return;
            const float second = AnswerBlast + AnswerGap, end = second + AnswerBlast;
            var on = t < AnswerBlast || (t >= second && t < end);
            ownWhistle.Set(on ? 1f : 0f);
            if (t >= end)
            {
                ownWhistle.Set(0f);
                answerFrom = -1;
            }
        }

        /// <summary>
        /// A few times a second: computes and applies the helper's levers from
        /// the lead's levers and the helper's own (or its MU group's) sensors.
        /// Returns the throttle/regulator set, for a steam helper's fireman.
        /// </summary>
        public float Tick(float now, float dt, bool standing, double locoForwardSpeed, HelperTelemetry telemetry, IReadOnlyList<TrainCar> muGroup)
        {
            var controls = session.Controls;
            var helperIsSteam = session.Steam != null;
            var input = new HelperInput
            {
                Dt = dt,
                Working = workAhead.HasValue,
                WantAhead = workAhead ?? lastAhead,
                SameWay = sameWay,
                Standing = standing,
                LocoForwardSpeed = locoForwardSpeed,
                HelperIsSteam = helperIsSteam,
                LeadIsSteam = leadIsSteam,
                LeadThrottle = Mathf.Clamp01(leadThrottle.Value),
                LeadReverser = leadReverser.Value,
                LeadDynamicBrake = leadDynamicBrake != null ? Mathf.Clamp01(leadDynamicBrake.Value) : 0f,
                CurrentReverser = controls.Reverser,
                EngineRunning = telemetry.EngineRunning,
                FuseOff = telemetry.FuseOff,
                GearboxFaulted = telemetry.GearboxFaulted,
                PowerCut = telemetry.PowerCut,
                DrivetrainMaxSpeed = telemetry.DrivetrainMaxSpeed,
                MotorHeat = telemetry.MotorHeat,
                AmpsShare = telemetry.AmpsShare,
                Slipping = telemetry.Slipping,
                SlipLevel = telemetry.SlipLevel,
                GripShare = telemetry.GripShare,
                UnsandedGripShare = telemetry.UnsandedGripShare,
                RailAdhesion = telemetry.RailAdhesion,
                SandLevel = telemetry.SandLevel,
            };

            var output = controller.Tick(input);
            controls.ApplyHelper(output, standing, now, Math.Abs(locoForwardSpeed), telemetry.Slipping, muGroup);
#if !PUBLIC_RELEASE
            if (output.Sand && dt > 0f)
                Session.SandSecondsForTest += dt;
#endif

            Status = DescribeStatus(input, output);
            session.Engineer.SetHelperStatus(Status);
            return (float)output.Throttle;
        }

        private string DescribeStatus(HelperInput input, HelperOutput output)
        {
            if (!input.Working)
                return heardGo ? "Helper: shut off, brake on; two long to go" : "Helper: waiting for two long";
            var wantAhead = input.WantAhead;
            switch (output.Limit)
            {
                case HelperLimit.FuseOff:
                    return "Helper: traction motor fuse off — reset it in the cab";
                case HelperLimit.GearboxFault:
                    return "Helper: gearbox shift didn't confirm — holding power off";
                case HelperLimit.EngineOff:
                    return Main.Settings != null && Main.Settings.AutoStart
                        ? "Helper: starting engine..."
                        : "Helper: engine is off";
                case HelperLimit.LeadBraking:
                    return $"Helper: ready {Way(wantAhead)}, lead braking — shut off";
                case HelperLimit.LeadOpposing:
                    return $"Helper: your reverser is set {Way(input.LeadReverser > 0.5)}; it works {Way(wantAhead)}: shut off";
                case HelperLimit.LeadNeutral:
                    return $"Helper: ready {Way(wantAhead)}, lead in neutral — shut off";
                case HelperLimit.TopSpeed:
                    return $"Helper: {Way(wantAhead)}, at top gear speed — shut off";
            }
            if (output.Throttle < 0.02)
                return $"Helper: ready {Way(wantAhead)}, shut off with you";

            var why = output.Limit switch
            {
                HelperLimit.HotMotors => " (eased: hot)",
                HelperLimit.AmpsLimit => " (eased: amps)",
                HelperLimit.WheelSlip => " (eased: wheel slip)",
                HelperLimit.RailGrip => " (eased: rail grip)",
                _ => "",
            };
            if (input.HelperIsSteam)
            {
                var cutoff = output.SteamReverser.HasValue ? Math.Abs(output.SteamReverser.Value - 0.5) * 200.0 : 0.0;
                return $"Helper: working {Way(wantAhead)}, regulator {output.Throttle * 100:F0}%, cutoff {cutoff:F0}%{why}";
            }
            return $"Helper: working {Way(wantAhead)}, throttle {output.Throttle * 100:F0}%{why}";
        }

        /// <summary>A way relative to the lead: its forward ("ahead") or reverse ("back").</summary>
        private static string Way(bool ahead) => ahead ? "ahead" : "back";

        /// <summary>It stops helping: whistle quiet; the controls' own release puts brake valves back.</summary>
        public void Release()
        {
            controller.Reset();
            ownWhistle?.Set(0f);
            answerFrom = -1;
        }
    }
}
