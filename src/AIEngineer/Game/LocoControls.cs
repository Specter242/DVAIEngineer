using System;
using System.Collections.Generic;
using System.Text;
using AIEngineer.Core.Driving;
using DV.CabControls.Spec;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>
    /// One cab control in the engineer's hand. It sets the control through
    /// the game's overrider (the lever follows) and remembers the value that
    /// took; any later change it didn't make is the player's hand. For a
    /// moment after each move a lever may still settle, so then only a
    /// bigger change counts.
    /// </summary>
    internal sealed class ControlHand
    {
        private const float SettleTime = 1.5f;
        private const float Moved = 0.06f;
        private const float MovedWhileSettling = 0.2f;
        private const float Deadband = 0.01f;

        private readonly OverridableBaseControl control;
        private float seen = float.NaN;
        private float settleUntil;

        public ControlHand(OverridableBaseControl control)
        {
            this.control = control;
        }

        public bool Present => control != null;

        public float Value => control != null ? control.Value : 0f;

        /// <summary>Whether the player moved the control since the engineer last set it.</summary>
        public bool TakenByPlayer(float now) =>
            control != null && !float.IsNaN(seen)
            && Mathf.Abs(control.Value - seen) > (now < settleUntil ? MovedWhileSettling : Moved);

        /// <summary>The engineer's setting and where the control stands now, for the log.</summary>
        public string Movement => control == null ? "" : $"{(float.IsNaN(seen) ? "-" : seen.ToString("F2"))} to {control.Value:F2}";

        // ---- The cab's own lever ----
        // The game loads a cab's levers only when the player steps into it, and a lever there may
        // move as it loads: Realistic Brakes' S-6 independent springs out of release to running
        // and out of quick application to slow application (Aro1225 and Ender, 2026-11-19).

        // The positions the cab's lever stays at, let go: its sprung notches' inner limits.
        private float springLo;
        private float springHi = 1f;
        // The cab lever's notches (0: smooth, or no cab loaded).
        private int cabNotches;
        // Until then, any change is the cab settling, not the player's hand.
        private float cabSettleUntil = float.NegativeInfinity;
        // Asked for this, the lever settled there: not asked again while it stands there.
        private float landedAsk = float.NaN;
        private float landedAt = float.NaN;

        /// <summary>The cab just loaded: until <paramref name="until"/> a change is the cab settling.</summary>
        public void CabLoaded(float until) => cabSettleUntil = until;

        /// <summary>What the cab's lever is: its notches, and the inner limits its spring holds it within (0 and 1 for none).</summary>
        public void CabLever(int notches, float lo, float hi)
        {
            cabNotches = notches;
            springLo = lo;
            springHi = hi;
        }

        /// <summary>No cab loaded: no spring, no notches but the control's own.</summary>
        public void CabGone()
        {
            CabLever(0, 0f, 1f);
            landedAsk = landedAt = float.NaN;
        }

        /// <summary>
        /// A change that isn't the player's: the cab settling as it loads,
        /// or the lever, just set, springing onto one of its notches. Taken
        /// as the engineer's own; says what moved, or null.
        /// </summary>
        public string Settle(float now)
        {
            if (control == null || float.IsNaN(seen))
                return null;
            var value = control.Value;
            if (Mathf.Abs(value - seen) <= Deadband)
                return null;
            var cabSettling = now < cabSettleUntil;
            // Onto a notch beside where it was set. Further than that, it is the player's hand.
            var onNotch = cabNotches > 1 && Mathf.Abs(value - seen) <= 1f / (cabNotches - 1) + 0.02f && Mathf.Abs(value * (cabNotches - 1) - Mathf.Round(value * (cabNotches - 1))) < 0.02f;
            if (!cabSettling && !(now < settleUntil && onNotch))
                return null;
            var said = $"{seen:F2} to {value:F2}";
            landedAsk = lastAsk;
            landedAt = value;
            seen = value;
            return said;
        }

        // What the engineer last asked for.
        private float lastAsk = float.NaN;

        /// <summary>The normalized control setting <see cref="Set"/> will actually command after spring clamping and notch quantization.</summary>
        public float Quantized(float want)
        {
            if (control == null)
                return 0f;
            want = Mathf.Clamp(Mathf.Clamp01(want), springLo, springHi);
            var steps = cabNotches > 1 ? cabNotches - 1f
                : control.IsNotched && control.NotchCount > 1f ? control.NotchCount - 1f
                : 0f;
            return steps >= 1f ? Mathf.Round(want * steps) / steps : want;
        }

        public void Set(float want, float now)
        {
            if (control == null)
                return;
            want = Mathf.Clamp01(want);
            // A sprung lever stays only within its spring's limits: asked beyond, it springs back
            // (and the engineer would take that for the player's hand).
            want = Mathf.Clamp(want, springLo, springHi);
            var askedBefore = lastAsk;
            lastAsk = want;
            // Asked for this before, the lever settled beside it, and stands there still: leave it.
            if (Mathf.Abs(want - landedAsk) < 0.001f && Mathf.Abs(control.Value - landedAt) <= Deadband)
            {
                seen = control.Value;
                return;
            }
            // A notched lever settles on a notch: ask for one, or it snaps back
            // and the engineer would set it again every tick (and take the snap
            // for the player's hand). Lever.notches / NotchCount counts positions
            // (0..N-1), so the normalized spacing is 1 / (notches - 1).
            var steps = cabNotches > 1 ? cabNotches - 1f
                : control.IsNotched && control.NotchCount > 1f ? control.NotchCount - 1f
                : 0f;
            if (steps >= 1f)
                want = Mathf.Round(want * steps) / steps;
            var value = control.Value;
            // Closing a control it had opened, it is closed whatever it reads: a throttle held at
            // idle (Realistic Brakes' traction cut) comes back only once the driver has closed it.
            if (Mathf.Abs(value - want) > Deadband || (want <= Deadband && askedBefore > Deadband))
            {
                control.Set(want);
                settleUntil = now + SettleTime;
            }
            // What took (a blocked control keeps its value), not what was asked.
            seen = control.Value;
        }

        /// <summary>
        /// Drives the control to exact zero whenever it reads any positive value,
        /// bypassing the normal movement deadband (required by the manual gearbox
        /// zero-power-shift interlock).
        /// </summary>
        public void ForceZero(float now)
        {
            if (control == null)
                return;
            lastAsk = 0f;
            landedAsk = float.NaN;
            landedAt = float.NaN;
            if (control.Value > 0f)
            {
                control.Set(0f);
                settleUntil = now + SettleTime;
            }
            seen = control.Value;
        }

        /// <summary>Whether the control now stands lower than the engineer left it.</summary>
        public bool Lowered => control != null && !float.IsNaN(seen) && control.Value < seen;

        /// <summary>Takes the control as it stands for the engineer's own setting.</summary>
        public void Adopt()
        {
            if (control != null)
                seen = control.Value;
        }

        /// <summary>Forget what it set, so the player's control isn't mistaken later.</summary>
        public void Release()
        {
            seen = float.NaN;
            lastAsk = float.NaN;
            landedAsk = float.NaN;
            landedAt = float.NaN;
            settleUntil = 0f;
        }
    }

    /// <summary>
    /// The loco's controls under the engineer: throttle, train and loco
    /// brakes, dynamic brake, and reverser. A manual-lap brake valve is
    /// worked to hold the brake pipe at the pressure a self-lapping valve
    /// would give for the same handle.
    /// </summary>
    internal sealed class LocoControls
    {
        private readonly TrainCar loco;
        private readonly BaseControlsOverrider overrider;
        private readonly ControlHand throttle;
        private readonly ControlHand trainBrake;
        private readonly ControlHand locoBrake;
        private readonly ControlHand dynamicBrake;
        private readonly ControlHand reverser;
        private readonly OverridableBaseControl sander;
        private readonly SandControl sandControl;
        private readonly HornControl horn;

        // After something else eased the throttle (wheel-slip protection): no more than this until then.
        private float throttleCeiling = 1f;
        private float ceilingUntil = float.NegativeInfinity;

        /// <summary>Seconds the throttle stays at or under where something else eased it to.</summary>
        private const float EasedHold = 4f;

        // Power asked and the throttle reading idle since then; after this long it is closed, and
        // opened again from idle no faster than this a second.
        private const float HeldAtIdle = 1f;
        private const float HeldReopenRate = 0.06f;
        private float heldAtIdleSince = float.NaN;
        private float heldCeiling = 1f;
        private float lastApply = float.NaN;
        private float lastBailOff = float.NegativeInfinity;

        /// <summary>A steam loco: the reverser is its cutoff, notched up as it gathers speed.</summary>
        public bool Steam { get; set; }

        /// <summary>A diesel-mechanical loco's manual gearbox(es); null for any other loco.</summary>
        public ManualGearboxRig Gearbox { get; set; }

        public LocoControls(TrainCar loco)
        {
            this.loco = loco;
            overrider = loco.SimController?.controlsOverrider;
            throttle = new ControlHand(overrider?.Throttle);
            trainBrake = new ControlHand(overrider?.Brake);
            locoBrake = new ControlHand(overrider?.IndependentBrake);
            dynamicBrake = new ControlHand(overrider?.DynamicBrake);
            reverser = new ControlHand(overrider?.Reverser);
            sander = overrider?.Sander;
            if (sander != null && loco.carLivery != null)
                sandControl = ReadSander(loco.carLivery.interiorPrefab, sander.portId)
                    ?? ReadSander(loco.carLivery.externalInteractablesPrefab, sander.portId) ?? default;
            horn = overrider?.Horn;
            hands = new[]
            {
                ("throttle", throttle, (OverridableBaseControl)overrider?.Throttle),
                ("reverser", reverser, (OverridableBaseControl)overrider?.Reverser),
                ("train brake", trainBrake, (OverridableBaseControl)overrider?.Brake),
                ("loco brake", locoBrake, (OverridableBaseControl)overrider?.IndependentBrake),
                ("dynamic brake", dynamicBrake, (OverridableBaseControl)overrider?.DynamicBrake),
            };
        }

        public bool Usable => overrider != null && throttle.Present && reverser.Present && (trainBrake.Present || locoBrake.Present);

        // ---- The cab ----

        /// <summary>Seconds after the cab loads in which a lever's change is the cab settling.</summary>
        private const float CabSettle = 2f;

        /// <summary>Minimum spacing between cab lever scans while the cab settles.</summary>
        private const float CabLeverScanInterval = 0.5f;

        private static readonly AccessTools.FieldRef<InteractablePortFeeder, Port> FeederPort = AccessTools.FieldRefAccess<InteractablePortFeeder, Port>("port");
        private static readonly AccessTools.FieldRef<OverridableBaseControl, Port> ControlPort = AccessTools.FieldRefAccess<OverridableBaseControl, Port>("controlPort");

        private bool cabWas;
        private float cabSettleUntil = float.NegativeInfinity;
        private GameObject readInterior;
        private bool cabLeverFinalRead;
        private float nextCabLeverRead = float.NegativeInfinity;

        private (string Name, ControlHand Hand, OverridableBaseControl Control)[] hands;

        /// <summary>
        /// Watches the loco's cab load and unload (the player stepping in
        /// and out), reads its levers' springs, and takes a lever's change
        /// as the cab settling rather than the player's hand. Called before
        /// <see cref="MovedByAnother"/>; says what settled, or null.
        /// </summary>
        public string WatchCab(float now)
        {
            var cab = loco != null && loco.IsInteriorLoaded;
            if (cab != cabWas)
            {
                cabWas = cab;
                if (cab)
                {
                    cabSettleUntil = now + CabSettle;
                    cabLeverFinalRead = false;
                    nextCabLeverRead = float.NegativeInfinity;
                }
                foreach (var h in hands)
                {
                    if (cab)
                        h.Hand.CabLoaded(cabSettleUntil);
                    else
                        h.Hand.CabGone();
                }
                Gearbox?.CabStateChanged(cab, cabSettleUntil);
            }
            // Its levers are fitted over a frame or two (another mod's too): scan at 0.5 s
            // intervals across the settle window, plus one final scan once it ends.
            var interior = cab ? loco.loadedInterior : null;
            if (!ReferenceEquals(interior, readInterior))
            {
                readInterior = interior;
                cabLeverFinalRead = false;
                nextCabLeverRead = float.NegativeInfinity;
            }
            if (interior != null && !cabLeverFinalRead)
            {
                var windowEnd = cabSettleUntil + 0.5f;
                if (now >= windowEnd)
                {
                    ReadCabLevers(interior);
                    cabLeverFinalRead = true;
                }
                else if (now >= nextCabLeverRead)
                {
                    ReadCabLevers(interior);
                    nextCabLeverRead = now + CabLeverScanInterval;
                }
            }
            StringBuilder said = null;
            foreach (var h in hands)
            {
                var moved = h.Hand.Settle(now);
                if (moved == null)
                    continue;
                said = said == null ? new StringBuilder() : said.Append(", ");
                said.Append(h.Name).Append(' ').Append(moved);
            }
            Gearbox?.SettleCab(now, ref said);
            return said?.ToString();
        }

        private void ReadCabLevers(GameObject interior)
        {
            if (interior == null)
                return;
            foreach (var feeder in interior.GetComponentsInChildren<InteractablePortFeeder>(true))
            {
                var port = FeederPort(feeder);
                if (port == null)
                    continue;
                foreach (var h in hands)
                {
                    if (h.Control == null || !ReferenceEquals(ControlPort(h.Control), port))
                        continue;
                    var lever = feeder.GetComponent<Lever>();
                    if (lever == null || !lever.useSteppedJoint || lever.notches < 2)
                    {
                        h.Hand.CabLever(0, 0f, 1f);
                        continue;
                    }
                    // Realistic Brakes widens a train brake handle as its cab loads: a notch past release
                    // (a diesel's filling stroke, sprung back) and past full service, the handle's value
                    // keeping the stock scale over the stock notches. Its lever's notches and spring aren't
                    // the value's: read as them, release was held a notch into service, and the train
                    // waited, then ran, with its brakes dragging (UserPaddingFTW, 2026-11-22). Any value
                    // set on it stays in the stock travel.
                    var stockNotches = BrakesMod.WidenedHandleStockNotches(feeder.gameObject);
                    if (stockNotches > 0)
                    {
                        h.Hand.CabLever(stockNotches, 0f, 1f);
                        continue;
                    }
                    var span = lever.notches - 1f;
                    var lo = lever.useInnerLimitSpring ? Mathf.Clamp01(lever.innerLimitMinNotch / span) : 0f;
                    var hi = lever.useInnerLimitSpring ? Mathf.Clamp01(lever.innerLimitMaxNotch / span) : 1f;
                    if (lever.useInnerLimitSpring && lever.invertDirection)
                        (lo, hi) = (1f - hi, 1f - lo);
                    h.Hand.CabLever(lever.notches, Mathf.Min(lo, hi), Mathf.Max(lo, hi));
                }
            }
        }

        /// <summary>The control <see cref="MovedByAnother"/> named, as the engineer left it and as it stands.</summary>
        public string Movement(string name)
        {
            foreach (var h in hands)
                if (h.Name == name)
                    return h.Hand.Movement;
            return Gearbox?.Movement(name) ?? "";
        }

        public bool HasDynamicBrake => dynamicBrake.Present;

        public bool HasLocoBrake => locoBrake.Present;

        public bool HasTrainBrakeControl => trainBrake.Present;

        public bool HasHorn => horn != null;

        /// <summary>Sets the loco's horn or whistle directly (1 blows full, 0 releases to rest); never triggers player hand-back.</summary>
        public void SetHorn(float level) => horn?.Set(level);

        public bool EngineRunning
        {
            get
            {
                var reader = overrider?.EngineOnReader;
                return reader == null || reader.IsOn;
            }
        }

        /// <summary>The reverser, 0 back, 0.5 neutral, 1 forward.</summary>
        public float Reverser => reverser.Value;

#if !PUBLIC_RELEASE
        internal bool BailRequested { get; private set; }
#endif
        /// <summary>The throttle (a steam loco's regulator), 0 to 1.</summary>
        public float Throttle => throttle.Value;
        public bool Sanding => sander != null && sander.Value > 0.01f;

        // Follow BaseControlsOverrider's prefab lookup even with the cab unloaded.
        // IsNotched alone is false for buttons and missing specs as well as smooth levers.
        private static SandControl? ReadSander(GameObject prefab, string portId)
        {
            if (prefab == null || !prefab.TryGetComponent<InteractablePortFeedersController>(out var feeders)
                || feeders.entries == null || string.IsNullOrEmpty(portId))
                return null;
            foreach (var feeder in feeders.entries)
            {
                if (feeder == null || feeder.portId != portId)
                    continue;
                if (feeder.GetComponent<ControlSpec>() is INotchedSpec spec)
                    return new SandControl(spec.IsNotched, spec.NotchCount);
                return default(SandControl);
            }
            return null;
        }

        private void ApplySand(float amount)
        {
            if (sander == null)
                return;
            var setting = sandControl.Setting(amount);
            if (setting > 0f && setting < 1f && !MultipleUnitLink.SameCabThroughout(loco))
                setting = 1f;
            if (Mathf.Abs(sander.Value - setting) > 0.01f)
                sander.Set(setting);
        }

        /// <summary>The control someone or something else has moved since the engineer set it, as the player reads it; null if none.</summary>
        public string MovedByAnother(float now) =>
            reverser.TakenByPlayer(now) ? "reverser"
            : trainBrake.TakenByPlayer(now) ? "train brake"
            : locoBrake.TakenByPlayer(now) ? "loco brake"
            : dynamicBrake.TakenByPlayer(now) ? "dynamic brake"
            : throttle.TakenByPlayer(now) ? "throttle"
            : Gearbox?.MovedByAnother(now);

        /// <summary>
        /// Whether all that was moved is the throttle, eased: what the
        /// game's wheel-slip and overheat protection gadgets do. With no
        /// one at the controls the engineer follows it rather than let go.
        /// </summary>
        public bool OnlyThrottleEased(float now) =>
            throttle.TakenByPlayer(now) && throttle.Lowered && !reverser.TakenByPlayer(now) && !trainBrake.TakenByPlayer(now)
            && !locoBrake.TakenByPlayer(now) && !dynamicBrake.TakenByPlayer(now) && Gearbox?.MovedByAnother(now) == null;

        /// <summary>Takes the eased throttle as its own, and opens it no further for a few seconds.</summary>
        public void FollowEasedThrottle(float now)
        {
            throttle.Adopt();
            throttleCeiling = throttle.Value;
            ceilingUntil = now + EasedHold;
        }

        public void Release()
        {
            if (cutoutsBefore.Count > 0)
            {
                foreach (var kv in cutoutsBefore)
                {
                    try
                    {
                        kv.Key?.SimController?.controlsOverrider?.BrakeCutout?.Set(kv.Value);
                    }
                    catch (Exception e)
                    {
                        Main.Warn($"a helper's brake valve couldn't be put back: {e.GetBaseException().Message}");
                    }
                }
                cutoutsBefore.Clear();
            }
            RestoreRescueValve();
            throttleCeiling = 1f;
            ceilingUntil = float.NegativeInfinity;
            heldAtIdleSince = float.NaN;
            heldCeiling = 1f;
            lastApply = float.NaN;
            lastBailOff = float.NegativeInfinity;
            throttle.Release();
            trainBrake.Release();
            locoBrake.Release();
            dynamicBrake.Release();
            reverser.Release();
            Gearbox?.Release();
        }

        /// <summary>The way the reverser drives the loco: true toward its front, false back, null in neutral.</summary>
        public bool? ReverserForward
        {
            get
            {
                if (!reverser.Present)
                    return null;
                var v = reverser.Value;
                return v > 0.6f ? true : v < 0.4f ? false : (bool?)null;
            }
        }

        /// <summary>
        /// Leaves the loco safe as the engineer lets go (not to the player):
        /// power off and the brakes on, so a train it was driving stops.
        /// </summary>
        public void Secure(float now)
        {
            // Each control by itself: one that throws (another mod's loco) mustn't leave the rest as they were.
            // A moving steam loco dropped into the corner before shutting the regulator won't drift hooked up.
            if (Steam && loco != null && Math.Abs(loco.GetForwardSpeed()) >= SteamGear.MovingSpeed)
                Try(() => reverser.Set(loco.GetForwardSpeed() > 0f ? 1f : 0f, now));
            Try(() => throttle.Set(0f, now));
            Try(() => dynamicBrake.Set(0f, now));
            Try(() => locoBrake.Set(1f, now));
            Try(() =>
            {
                if (trainBrake.Present)
                {
                    var brakes = loco.brakeSystem;
                    trainBrake.Set(brakes == null || brakes.selfLappingController ? 0.8f : 0.7f, now);
                }
            });
            Try(() => sander?.Set(0f));
            Try(() => horn?.Set(0f));
            Release();
        }

        private static void Try(Action set)
        {
            try
            {
                set();
            }
            catch (Exception e)
            {
                Main.Warn($"a control couldn't be set while securing a loco: {e.GetBaseException().Message}");
            }
        }

        /// <summary>Gets the loco ready to be driven: brake valve cut in, loco hand brake off.</summary>
        public void Prepare()
        {
            CutIn();
            ReleaseHandbrake();
        }

        /// <summary>Cuts in the brake valve, to work the train's brake from this loco.</summary>
        public void CutIn()
        {
            overrider?.BrakeCutout?.Set(1f);
            // Cut in for its own work: nothing of a rescue is left to put back.
            loco.TrainsetChanged -= RescueTrainChanged;
            rescueValveBefore = float.NaN;
        }

        private readonly Dictionary<TrainCar, float> cutoutsBefore = new Dictionary<TrainCar, float>();

        // A rescue joins a live player pipe. Keep the valve isolated even if
        // the crew stands down while still attached. A fresh independent
        // departure cuts it back in through Prepare after separation.
        private float rescueValveBefore = float.NaN;

        /// <summary>Whether the brake valve is still cut out from a rescue that ended coupled.</summary>
        internal bool RescueValveIsolated => !float.IsNaN(rescueValveBefore);

        private void RescueTrainChanged(Trainset set)
        {
            if (set != null && set.cars.Count == 1)
                RestoreRescueValve();
        }

        private void RestoreRescueValve()
        {
            if (!RescueValveIsolated)
                return;
            try
            {
                // On the player's train still, its open valve would work the train's brakes.
                if (loco == null || loco.trainset == null)
                    return;
                if (loco.trainset.cars.Count > 1)
                {
                    // Nothing ticks once the crew has stood down: put back when the player uncouples it.
                    loco.TrainsetChanged -= RescueTrainChanged;
                    loco.TrainsetChanged += RescueTrainChanged;
                    return;
                }
                loco.TrainsetChanged -= RescueTrainChanged;
                loco.SimController?.controlsOverrider?.BrakeCutout?.Set(rescueValveBefore);
                rescueValveBefore = float.NaN;
            }
            catch (Exception e)
            {
                Main.Warn($"a rescue helper's brake valve couldn't be put back: {e.GetBaseException().Message}");
            }
        }

        internal bool IsolateRescueValve()
        {
            var valve = loco.SimController?.controlsOverrider?.BrakeCutout;
            if (valve == null)
                return false;
            if (!RescueValveIsolated)
                rescueValveBefore = valve.Value;
            valve.Set(0f);
            return valve.Value <= 0.01f;
        }

        /// <summary>Cuts a helper's brake valve out, noting how it stood.</summary>
        internal void CutOutForHelping() => EnsureBrakeCutout(loco);

        internal void CutOutForHelping(TrainCar partner) => EnsureBrakeCutout(partner);

        // A partner that has left the helper's MU group gets its brake valve back as it stood.
        private void RestoreDeparted(IReadOnlyList<TrainCar> muGroup)
        {
            TrainCar departed = null;
            foreach (var kv in cutoutsBefore)
            {
                var stays = ReferenceEquals(kv.Key, loco);
                for (var i = 0; i < muGroup.Count && !stays; i++)
                    stays = ReferenceEquals(muGroup[i], kv.Key);
                if (!stays)
                {
                    departed = kv.Key;
                    break;
                }
            }
            if (ReferenceEquals(departed, null))
                return;
            var before = cutoutsBefore[departed];
            cutoutsBefore.Remove(departed);
            if (departed != null)
                departed.SimController?.controlsOverrider?.BrakeCutout?.Set(before);
        }

        private void EnsureBrakeCutout(TrainCar car)
        {
            var cutout = car != null ? car.SimController?.controlsOverrider?.BrakeCutout : null;
            if (cutout == null)
                return;
            // A rescue's own valve is put back by itself, as the two part.
            if (!cutoutsBefore.ContainsKey(car) && !(car == loco && RescueValveIsolated))
                cutoutsBefore[car] = cutout.Value;
            // Checked each time: starting its engine cuts the valve in.
            if (cutout.Value > 0.01f)
                cutout.Set(0f);
        }

        /// <summary>
        /// Applies a helper's output for any locomotive type (steam, diesel,
        /// electric, manual gearbox, or MU'd helper group): cuts out automatic
        /// brake valves across the helper's MU group, never touches the train
        /// brake, works manual gearboxes through <see cref="Gearbox"/>, enforces
        /// standing-only reversing on non-steam locos, and sets sander and
        /// independent brake.
        /// </summary>
        public void ApplyHelper(HelperOutput output, bool standing, float now, double speed, bool slipping, IReadOnlyList<TrainCar> muGroup = null)
        {
            CutOutForHelping();
            if (muGroup != null)
            {
                for (var i = 0; i < muGroup.Count; i++)
                    EnsureBrakeCutout(muGroup[i]);
                RestoreDeparted(muGroup);
            }

            var power = (float)output.Throttle;
            var dyn = 0f;
            if (now < ceilingUntil)
                power = Mathf.Min(power, throttleCeiling);
            var shifting = false;
            if (Gearbox != null)
            {
                var gearOut = Gearbox.Step(throttle.Value, dynamicBrake.Value, power, dyn, speed, standing, slipping, now);
                if (gearOut.CutPower)
                {
                    power = 0f;
                    dyn = 0f;
                    shifting = true;
                }
                else if (gearOut.ThrottleScale < 1.0)
                {
                    power *= (float)gearOut.ThrottleScale;
                }
            }
            var since = float.IsNaN(lastApply) ? 0f : Mathf.Max(0f, now - lastApply);
            lastApply = now;
            if (heldCeiling < 1f)
            {
                power = Mathf.Min(power, heldCeiling);
                heldCeiling = Mathf.Min(1f, heldCeiling + HeldReopenRate * since);
            }
            if (!shifting && throttle.Quantized(power) > 0.05f && throttle.Value < 0.001f)
            {
                if (float.IsNaN(heldAtIdleSince))
                    heldAtIdleSince = now;
                else if (now - heldAtIdleSince > HeldAtIdle)
                {
                    heldAtIdleSince = now;
                    heldCeiling = 0f;
                    power = 0f;
                    Main.Log($"{loco.ID}: helper throttle stays at idle with power asked (a power cut?); closing it to reset");
                }
            }
            else
                heldAtIdleSince = float.NaN;

            if (Steam)
            {
                var wantRev = output.SteamReverser;
                if (power < (float)SteamGear.ShutThrottle)
                {
                    if (wantRev.HasValue)
                        SetHelperSteamReverser((float)wantRev.Value, now);
                    throttle.Set(power, now);
                }
                else
                {
                    throttle.Set(power, now);
                    if (wantRev.HasValue)
                        SetHelperSteamReverser((float)wantRev.Value, now);
                }
            }
            else
            {
                if (output.Forward.HasValue)
                {
                    var want = output.Forward.Value ? 1f : 0f;
                    if (Mathf.Abs(reverser.Value - want) > 0.01f)
                    {
                        throttle.ForceZero(now);
                        power = 0f;
                        // Throw a non-steam reverser at a stand, or out of neutral into the
                        // direction the train is already rolling (e.g. if the lead started
                        // moving during the 2 s whistle end-of-signal window) — never plug-reverse.
                        var locoV = loco != null ? loco.GetForwardSpeed() : 0f;
                        var inNeutral = reverser.Value > 0.4f && reverser.Value < 0.6f;
                        var rollingSameWay = output.Forward.Value ? locoV >= -0.05f : locoV <= 0.05f;
                        if (standing || (inNeutral && rollingSameWay))
                            reverser.Set(want, now);
                    }
                }
                if (shifting)
                    throttle.ForceZero(now);
                else
                    throttle.Set(power, now);
            }
            ApplySand(output.SandAmount);
            if (shifting)
                dynamicBrake.ForceZero(now);
            else
                dynamicBrake.Set(0f, now);
            var locoBrakeOut = (float)output.LocoBrake;
            if (shifting && standing)
                locoBrakeOut = Mathf.Max(locoBrakeOut, 1f);
            WorkLocoBrake(locoBrakeOut, 0f, now);
        }

        private void SetHelperSteamReverser(float want, float now)
        {
            var tol = want <= 0.01f || want >= 0.99f ? 0.01f : 0.03f;
            if (Mathf.Abs(reverser.Value - want) <= tol)
                return;
            var turning = (reverser.Value > 0.5f) != (want > 0.5f);
            if (turning)
                throttle.Set(0f, now);
            reverser.Set(want, now);
        }

        /// <summary>Leaves a helper safe when stopping: shuts off power, dynamic brake, and sander, applies its own independent brake (train brake stays the lead's).</summary>
        public void SecureHelper(float now)
        {
            if (Steam && loco != null && Math.Abs(loco.GetForwardSpeed()) >= SteamGear.MovingSpeed)
                Try(() => reverser.Set(loco.GetForwardSpeed() > 0f ? 1f : 0f, now));
            Try(() => throttle.Set(0f, now));
            Try(() => dynamicBrake.Set(0f, now));
            Try(() => sander?.Set(0f));
            Try(() => WorkLocoBrake(1f, 0f, now));
        }

        /// <summary>Takes off the loco's own hand brake, by its cab control so the wheel follows.</summary>
        public void ReleaseHandbrake() => overrider?.Handbrake?.Set(0f);

        /// <summary>Opens a steam loco's air pump, if it has one shut.</summary>
        public void StartAirPump()
        {
            var pump = overrider?.AirPump;
            if (pump != null && pump.Value < 0.5f)
                pump.Set(1f);
        }

        /// <summary>Sets the loco's hand brake, by its cab control where it has one: an S282's is its tender's.</summary>
        public void ApplyHandbrake()
        {
            var wheel = overrider?.Handbrake;
            if (wheel != null)
            {
                if (wheel.Value < 0.95f)
                    wheel.Set(1f);
            }
            else if (loco != null && loco.brakeSystem != null && loco.brakeSystem.hasHandbrake && loco.brakeSystem.handbrakePosition < 0.95f)
                loco.brakeSystem.SetHandbrakePosition(1f);
        }

        /// <param name="forward">Whether the loco moves toward its own front; null leaves the reverser.</param>
        /// <param name="standing">Whether the train stands: the reverser moves only then.</param>
        /// <param name="speed">Speed, m/s, either way: a steam loco's cutoff is notched up with it.</param>
        /// <param name="slipping">Whether driven wheels are currently slipping.</param>
        public void Apply(ControlOutput output, bool? forward, bool standing, float now, double speed = 0, bool slipping = false)
        {
#if !PUBLIC_RELEASE
            BailRequested = output.BailOff;
#endif
            var power = (float)output.Throttle;
            var dyn = (float)output.DynamicBrake;
            if (now < ceilingUntil)
                power = Mathf.Min(power, throttleCeiling);
            var shifting = false;
            if (Gearbox != null)
            {
                var gearOut = Gearbox.Step(throttle.Value, dynamicBrake.Value, power, dyn, speed, standing, slipping, now);
                if (gearOut.CutPower)
                {
                    // Zero-power-shift interlock: throttle and dynamic brake/retarder must stay at zero
                    // before moving levers and through the transmission transition.
                    power = 0f;
                    dyn = 0f;
                    shifting = true;
                }
                else if (gearOut.ThrottleScale < 1.0)
                {
                    power *= (float)gearOut.ThrottleScale;
                }
            }
            // Power asked and the throttle held at idle a while: close it once, as a driver resets
            // a power cut (Realistic Brakes cuts a diesel's power while the brake pipe is low, and
            // gives it back only once the pipe has recharged and the throttle is closed; the engineer
            // opening it at 4.2 bar, before the cut's 4.5, stood at full throttle and 0 kN, 2026-11-19).
            // Then it opens again from idle at a notch's pace: the engineer's own throttle wound up
            // while it was held, and taken at once the current blew the motors' fuse at a stand
            // (a DE2 under Realistic Brakes, 0.83 from idle, 2026-11-20).
            var since = float.IsNaN(lastApply) ? 0f : Mathf.Max(0f, now - lastApply);
            lastApply = now;
            if (heldCeiling < 1f)
            {
                power = Mathf.Min(power, heldCeiling);
                heldCeiling = Mathf.Min(1f, heldCeiling + HeldReopenRate * since);
            }
            // Only count "held at idle" when we are actually asking for a non-zero throttle setting
            // after both our reopen ramp and notch quantization (coarse-notched throttles like DM1U
            // round small power requests to notch 0; resetting on those deadlocks reopening).
            if (!shifting && throttle.Quantized(power) > 0.05f && throttle.Value < 0.001f)
            {
                if (float.IsNaN(heldAtIdleSince))
                    heldAtIdleSince = now;
                else if (now - heldAtIdleSince > HeldAtIdle)
                {
                    heldAtIdleSince = now;
                    heldCeiling = 0f;
                    power = 0f;
                    Main.Log($"{loco.ID}: the throttle stays at idle with power asked (a power cut?); closing it to reset");
                }
            }
            else
                heldAtIdleSince = float.NaN;

            if (Steam)
            {
                var locoSpeed = loco != null ? loco.GetForwardSpeed() : (float)speed;
                var moving = Math.Abs(locoSpeed) >= SteamGear.MovingSpeed;
                var opposing = moving && forward.HasValue && (locoSpeed > 0f) != forward.Value;
                var sameWay = !forward.HasValue || ((reverser.Value > 0.5f) == forward.Value && Mathf.Abs(reverser.Value - 0.5f) > 0.1f);
                if (opposing || !sameWay)
                    power = 0f;
                var wantRev = SteamGear.Reverser(locoSpeed, power, forward, reverser.Value, output.CutoffTrim);
                // Dropping to the corner before shutting the regulator (and cracking the regulator
                // before hooking up) keeps Realistic Firing from ever seeing a frame hooked up
                // with the throttle shut.
                if (power < (float)SteamGear.ShutThrottle)
                {
                    if (wantRev.HasValue)
                        SetSteamReverser((float)wantRev.Value, standing, now);
                    throttle.Set(power, now);
                }
                else
                {
                    throttle.Set(power, now);
                    if (wantRev.HasValue)
                        SetSteamReverser((float)wantRev.Value, standing, now);
                }
            }
            else
            {
                if (forward.HasValue)
                {
                    var want = forward.Value ? 1f : 0f;
                    if (Mathf.Abs(reverser.Value - want) > 0.01f)
                    {
                        // The reverser moves only at a stand, and with the throttle shut
                        // (the game blocks it otherwise); until then, no power.
                        throttle.ForceZero(now);
                        power = 0f;
                        if (standing)
                            reverser.Set(want, now);
                    }
                }
                if (shifting)
                    throttle.ForceZero(now);
                else
                    throttle.Set(power, now);
            }
            ApplySand(output.SandAmount);
            if (shifting)
                dynamicBrake.ForceZero(now);
            else
                dynamicBrake.Set(dyn, now);
            var locoBrakeOut = (float)output.LocoBrake;
            var trainBrakeOut = (float)output.TrainBrake;
            var holdStandingShift = shifting && standing;
            if (holdStandingShift)
                locoBrakeOut = Mathf.Max(locoBrakeOut, 1f);
            WorkLocoBrake(locoBrakeOut, trainBrakeOut, now);
            WorkTrainBrake(trainBrakeOut, now, holdNoRelease: holdStandingShift);
            if (output.BailOff && BrakesMod.Active && trainBrakeOut > 0.01f
                && (locoBrakeOut <= 0.01f || !BrakesMod.IsManualLapIndependent(loco)))
                BailServiceApplication(now, locoBrakeOut);
        }

        /// <summary>
        /// Bails off the locomotive's (and any MU partners') automatic brake part
        /// during a moving Realistic Brakes service reduction: checks cylinder
        /// pressure before and after so each new reduction is bailed once it
        /// builds, without spamming when already bailed. When graduated
        /// independent spotting is active on a self-lapping engine, bails only
        /// when automatic pressure exceeds the graduated independent target.
        /// </summary>
        private void BailServiceApplication(float now, float locoBrakeOut)
        {
            if (loco == null || now - lastBailOff < 0.5f)
                return;
            var bs = loco.brakeSystem;
            if (bs != null && bs.brakePipePressure < 2.5f)
                return;
            var floor = locoBrakeOut <= 0.01f ? 0.15f : locoBrakeOut * 3.8f + 0.35f;
            var cyl = BrakesMod.CylinderPressure(loco);
            if (cyl <= floor)
            {
                // Also check MU-linked locos in case a partner still holds automatic cylinder pressure.
                var set = loco.trainset;
                if (set != null)
                {
                    for (var i = 0; i < set.cars.Count; i++)
                    {
                        var other = set.cars[i];
                        if (other != null && other != loco && other.IsLoco && Session.AreMuLinked(loco, other))
                        {
                            var pCyl = BrakesMod.CylinderPressure(other);
                            if (pCyl > cyl)
                                cyl = pCyl;
                        }
                    }
                }
            }
            if (cyl <= floor)
                return;
            var bailed = BrakesMod.BailOff(loco);
            lastBailOff = now;
            if (bailed >= 0.35f)
            {
                var after = BrakesMod.CylinderPressure(loco);
                Main.Log($"{loco.ID}: bailed off {bailed:F1} bar of engine brake (cylinder now {after:F2} bar; train brake stays on)");
            }
        }

        private void WorkLocoBrake(float level, float trainBrakeLevel, float now)
        {
            if (!locoBrake.Present)
                return;
            if (!BrakesMod.IsManualLapIndependent(loco))
            {
                locoBrake.Set(level, now);
                return;
            }
            // Realistic Brakes' S-6 independent (American E-T steam: S060, S282) is manual-lap:
            // 0.25 running, 0.50 lap, 0.75 slow application, 1.00 quick application.
            var cyl = BrakesMod.CylinderPressure(loco);
            var handle = (float)ManualLapIndependent.Handle(level, cyl);
            locoBrake.Set(handle, now);
            // Releasing on E-T requires the H-6 automatic valve in Running (not Release or Holding)
            // so the release pipe opens; bail off if cylinder pressure is still held on the engine.
            if (level <= 0.01f && trainBrakeLevel <= 0.01f)
            {
                var cleared = BrakesMod.EnsureRunning(loco);
                if ((cleared || cyl > 0.15f) && now - lastBailOff >= 1.5f)
                {
                    var bailed = BrakesMod.BailOff(loco);
                    lastBailOff = now;
                    if (bailed > 0.05f)
                        Main.Log($"{loco.ID}: bailed off {bailed:F1} bar of engine brake to release{(cleared ? " (H-6 returned to running)" : "")}");
                }
            }
        }

        private void SetSteamReverser(float want, bool standing, float now)
        {
            var tol = want <= 0.01f || want >= 0.99f ? 0.01f : 0.03f;
            if (Mathf.Abs(reverser.Value - want) <= tol)
                return;
            var crossing = (reverser.Value > 0.5f) != (want > 0.5f) || Mathf.Abs(reverser.Value - 0.5f) <= 0.1f;
            if (crossing)
            {
                throttle.Set(0f, now);
                if (!standing)
                    return;
            }
            reverser.Set(want, now);
        }

        private void WorkTrainBrake(float level, float now, bool holdNoRelease = false)
        {
            if (!trainBrake.Present)
                return;
            var brakes = loco.brakeSystem;
            if (brakes == null || brakes.selfLappingController)
            {
                if (holdNoRelease)
                    level = Mathf.Max(level, trainBrake.Value);
                if (!holdNoRelease && level <= 0.01f)
                    BrakesMod.EnsureRunning(loco);
                trainBrake.Set(level, now);
                return;
            }
            if (!holdNoRelease && level <= 0.01f)
                BrakesMod.EnsureRunning(loco);
            // Manual lap: above 0.9 emergency, 0.5-0.9 apply, 0.1-0.5 lap, below release.
            // During a standing gearbox shift (holdNoRelease), or under direct-release air
            // (American equipment on engine or cars) while an application is commanded
            // (level > 0.01), lap instead of releasing when pipe dips slightly below target —
            // moving H-6 to running even briefly kicks off the entire train and clears any
            // bail-off. European/graduated-release manual-lap valves still feed up (0f) so
            // they can graduate off or counter pipe leakage.
            var target = Mathf.Lerp(6f, 4.5f, level);
            var pipe = brakes.brakePipePressure;
            float handle;
            if (level <= 0.01f)
                handle = holdNoRelease ? 0.3f : 0f;
            else if (pipe < target - 0.12f)
                handle = holdNoRelease || BrakesMod.IsDirectRelease(loco) ? 0.3f : 0f;
            else if (pipe > target + 0.06f)
                handle = 0.7f;
            else
                handle = 0.3f;
            trainBrake.Set(handle, now);
        }
    }
}
