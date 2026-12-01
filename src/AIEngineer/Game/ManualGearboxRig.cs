using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AIEngineer.Core.Driving;
using DV.CabControls.Spec;
using DV.Simulation.Ports;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>
    /// One external-input sim port worked by the engineer (such as a manual
    /// gearbox lever, which has no <c>OverridableBaseControl</c>). Mirrors
    /// <see cref="ControlHand"/>: moves the cab lever through
    /// <see cref="Port.ExternalValueUpdate"/>, settles cab-load snaps, and
    /// detects when the player moves the lever to a different notch.
    /// </summary>
    internal sealed class PortHand
    {
        private const float SettleTime = 1.5f;
        // A single-notch move on a 7-gear lever is 1/6 (~0.167), so even while
        // settling we treat any move past 0.06 off the expected notch as intervention.
        private const float Moved = 0.06f;
        private const float ExpectedSnapTol = 0.02f;
        private const float Deadband = 0.01f;

        private readonly Port port;
        private readonly int gearCount;
        private float seen = float.NaN;
        private float expected = float.NaN;
        private float settleUntil;
        private float cabSettleUntil = float.NegativeInfinity;

        public PortHand(Port port, int gearCount)
        {
            this.port = port;
            this.gearCount = gearCount;
        }

        public Port Port => port;

        public float Value => port != null ? port.Value : 0f;

        private int DecodeNotch(float value) =>
            gearCount > 1 ? Mathf.RoundToInt(value * (gearCount - 1)) : 0;

        public bool TakenByPlayer(float now)
        {
            if (port == null || float.IsNaN(seen))
                return false;
            var value = port.Value;
            // Match ManualTransmissionInput's exact notch decoding so even a 1-notch move
            // on a high-gear-count modded box (spacing < 0.06) triggers hand-back.
            if (gearCount > 1 && DecodeNotch(value) != DecodeNotch(seen))
                return true;
            return Mathf.Abs(value - seen) > Moved;
        }

        public string Movement => port == null ? "" : $"{(float.IsNaN(seen) ? "-" : seen.ToString("F2"))} to {port.Value:F2}";

        public void CabLoaded(float until) => cabSettleUntil = until;

        public void CabGone() { }

        public string Settle(float now)
        {
            if (port == null || float.IsNaN(seen))
                return null;
            var value = port.Value;
            if (Mathf.Abs(value - seen) <= Deadband)
                return null;
            // Only absorb a small float/notch-quantization snap back onto the expected notch
            // (during cab-load synchronization or post-shift settle) — never swallow a player
            // moving the lever to a different notch, even right after boarding the cab.
            var settling = now < cabSettleUntil || now < settleUntil;
            var sameNotch = gearCount <= 1 || DecodeNotch(value) == DecodeNotch(expected);
            var snapToExpected = settling && !float.IsNaN(expected) && sameNotch && Mathf.Abs(value - expected) < ExpectedSnapTol;
            if (!snapToExpected)
                return null;
            var said = $"{seen:F2} to {value:F2}";
            seen = value;
            return said;
        }

        public void SetNotch(int notch, int count, float now)
        {
            if (port == null || count <= 0)
                return;
            var want = count > 1 ? Mathf.Clamp01(notch / (float)(count - 1)) : 0f;
            expected = want;
            if ((gearCount > 1 && DecodeNotch(port.Value) != notch) || Mathf.Abs(port.Value - want) > Deadband)
            {
                port.ExternalValueUpdate(want);
                settleUntil = now + SettleTime;
            }
            seen = port.Value;
        }

        public void AdoptIfUnseen()
        {
            if (port != null && float.IsNaN(seen))
            {
                seen = port.Value;
                expected = port.Value;
            }
        }

        public void Release()
        {
            seen = float.NaN;
            expected = float.NaN;
            settleUntil = 0f;
        }
    }

    /// <summary>
    /// Game-side bridge for a diesel-mechanical locomotive's manual gearbox(es)
    /// (DM3's two 3-speed boxes, DM1U's N+6 single box, and modded
    /// <see cref="ManualTransmissionInput"/>/<see cref="SmoothTransmission"/>
    /// setups). Strictly verifies each command connection and traces the exact
    /// wheel-to-shaft RPM path before accepting a locomotive; reads engine RPM,
    /// measured and rolling wheel RPM, actual transmission ratios, and every
    /// connected thermal sensor along the drivetrain.
    /// </summary>
    internal sealed class ManualGearboxRig
    {
        internal static readonly AccessTools.FieldRef<PortReference, Port> ReferencedPort =
            AccessTools.FieldRefAccess<PortReference, Port>("port");

        internal static readonly AccessTools.FieldRef<ManualTransmissionInput, bool> Gear0IsNeutral =
            AccessTools.FieldRefAccess<ManualTransmissionInput, bool>("gear0IsNeutral");

        internal static readonly FieldInfo DirectOverheatThresholdField =
            AccessTools.Field(typeof(DieselEngineDirect), "overheatingThreshold");

        private sealed class Box
        {
            public string Name;
            public ManualTransmissionInput Input;
            public SmoothTransmission Transmission;
            public PortHand Hand;
        }

        private readonly struct FixedFactor
        {
            public readonly Port Port;
            public readonly bool Invert;

            public FixedFactor(Port port, bool invert)
            {
                Port = port;
                Invert = invert;
            }
        }

        private readonly struct ThermalSensor
        {
            public readonly PortReference Temperature;
            public readonly float Threshold;

            public ThermalSensor(PortReference temperature, float threshold)
            {
                Temperature = temperature;
                Threshold = threshold;
            }
        }

        private readonly TrainCar loco;
        private readonly Box[] boxes;
        private readonly ManualGearbox gearbox;
        private readonly Port engineRpmPort;
        private readonly Port engineMaxRpmPort;
        private readonly Port engineIdleRpmNormalizedPort;
        private readonly float fixedMaxRpm;
        private readonly float fixedIdleRpm;
        private readonly float wheelRadius;
        private readonly Port wheelRpmPort;
        private readonly FixedFactor[] fixedFactors;
        private readonly ThermalSensor[] thermalSensors;
        private readonly int[] currentNotches;
        private readonly double[] currentBoxRatios;
        private float lastStep = float.NaN;
        private bool faultLogged;

        private ManualGearboxRig(
            TrainCar loco,
            Box[] boxes,
            ManualGearbox gearbox,
            Port engineRpmPort,
            Port engineMaxRpmPort,
            Port engineIdleRpmNormalizedPort,
            float fixedMaxRpm,
            float fixedIdleRpm,
            float wheelRadius,
            Port wheelRpmPort,
            FixedFactor[] fixedFactors,
            ThermalSensor[] thermalSensors)
        {
            this.loco = loco;
            this.boxes = boxes;
            this.gearbox = gearbox;
            this.engineRpmPort = engineRpmPort;
            this.engineMaxRpmPort = engineMaxRpmPort;
            this.engineIdleRpmNormalizedPort = engineIdleRpmNormalizedPort;
            this.fixedMaxRpm = fixedMaxRpm;
            this.fixedIdleRpm = fixedIdleRpm;
            this.wheelRadius = wheelRadius;
            this.wheelRpmPort = wheelRpmPort;
            this.fixedFactors = fixedFactors;
            this.thermalSensors = thermalSensors;
            currentNotches = new int[boxes.Length];
            currentBoxRatios = new double[boxes.Length];
        }

        /// <summary>True when a locomotive has manual transmission inputs that must be driven by a gearbox rig.</summary>
        public static bool HasManualTransmission(TrainCar loco)
        {
            var flow = loco?.SimController?.simFlow;
            if (flow == null)
                return false;
            foreach (var comp in flow.OrderedSimComps)
            {
                if (comp is ManualTransmissionInput)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Builds a gearbox rig for a diesel-mechanical locomotive, or null if
        /// the loco has no manual gearbox or its command/RPM drivetrain graph
        /// cannot be strictly verified.
        /// </summary>
        public static ManualGearboxRig For(TrainCar loco)
        {
            var flow = loco?.SimController?.simFlow;
            if (flow == null)
                return null;
            var radius = loco.carLivery?.parentType != null ? loco.carLivery.parentType.wheelRadius : 0f;
            if (radius <= 0.05f)
                return null;

            var inputs = new List<ManualTransmissionInput>();
            var transmissions = new List<SmoothTransmission>();
            DieselEngineDirect direct = null;
            DieselEngineDirectDrive directDrive = null;
            Traction traction = null;
            var engineCount = 0;
            var tractionCount = 0;
            var ownerByPort = new Dictionary<Port, SimComponent>();

            foreach (var comp in flow.OrderedSimComps)
            {
                if (comp is ManualTransmissionInput mti)
                    inputs.Add(mti);
                else if (comp is SmoothTransmission st)
                    transmissions.Add(st);
                else if (comp is DieselEngineDirect d)
                {
                    direct = d;
                    engineCount++;
                }
                else if (comp is DieselEngineDirectDrive dd)
                {
                    directDrive = dd;
                    engineCount++;
                }
                else if (comp is Traction tr)
                {
                    traction = tr;
                    tractionCount++;
                }

                foreach (var p in comp.GetAllPorts())
                {
                    if (p != null && !ownerByPort.ContainsKey(p))
                        ownerByPort[p] = comp;
                }
            }

            if (inputs.Count == 0 || transmissions.Count != inputs.Count)
                return null;
            if (tractionCount != 1 || traction == null || traction.wheelRpmExtIn == null)
                return null;
            if (engineCount != 1 || (direct == null && directDrive == null))
                return null;

            // Keep deterministic order (e.g. gearInputA before gearInputB).
            inputs.Sort((a, b) => string.CompareOrdinal(a.id, b.id));

            var used = new HashSet<SmoothTransmission>();
            var pairedTransmissions = new HashSet<SmoothTransmission>();
            var boxes = new Box[inputs.Count];
            var boxRatios = new double[inputs.Count][];
            var maxTransition = 0.0;

            for (var i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                // Require a strict 1:1 command connection: exactly one SmoothTransmission.gearReader
                // reading this ManualTransmissionInput.gearReadOut (reject fan-out to a second
                // transmission that would shift unchecked when moving this lever).
                SmoothTransmission match = null;
                foreach (var st in transmissions)
                {
                    if (st.gearReader != null && st.gearReader.IsConnected && ReferenceEquals(ReferencedPort(st.gearReader), input.gearReadOut))
                    {
                        if (match != null || used.Contains(st))
                            return null;
                        match = st;
                    }
                }
                if (match == null || match.gearRatios == null || match.gearRatios.Length == 0)
                    return null;
                // Verify ManualTransmissionInput's notch count matches SmoothTransmission's gear table
                // so the normalized fraction written to controlExtIn decodes to the exact validated gear.
                if (input.numOfGearsReader == null || !input.numOfGearsReader.IsConnected
                    || Mathf.RoundToInt(input.numOfGearsReader.Value) != match.gearRatios.Length)
                    return null;
                // Decline inconsistent neutral definitions where notch 0 forces reverserReadOut
                // to zero (neutral) while SmoothTransmission reports a non-zero ratio for notch 0.
                if (Gear0IsNeutral(input) && match.gearRatios[0] != 0f)
                    return null;
                used.Add(match);
                pairedTransmissions.Add(match);
                var ratios = new double[match.gearRatios.Length];
                var anyPositive = false;
                for (var g = 0; g < ratios.Length; g++)
                {
                    var r = match.gearRatios[g];
                    if (float.IsNaN(r) || float.IsInfinity(r) || r < 0f)
                        return null;
                    ratios[g] = r;
                    if (ratios[g] > 0)
                        anyPositive = true;
                }
                if (!anyPositive)
                    return null;
                boxRatios[i] = ratios;
                if (match.transitionTime > maxTransition)
                    maxTransition = match.transitionTime;
                var name = inputs.Count == 1 ? "gearbox"
                    : inputs.Count == 2 ? (i == 0 ? "gearbox A" : "gearbox B")
                    : $"gearbox {i + 1}";
                boxes[i] = new Box
                {
                    Name = name,
                    Input = input,
                    Transmission = match,
                    Hand = new PortHand(input.controlExtIn, ratios.Length),
                };
            }

            // Trace the exact wheel-to-shaft RPM calculation path from the engine's driven RPM input
            // back to traction.wheelRpmExtIn and every paired SmoothTransmission.gearRatioReadOut.
            var startRef = direct != null ? direct.drivenRpm : directDrive.driveShaftRpmReader;
            var fixedFactors = new List<FixedFactor>();
            var tracedHydraulics = new List<HydraulicTransmission>();
            if (!TraceDrivetrainRpm(startRef, traction.wheelRpmExtIn, pairedTransmissions, ownerByPort, fixedFactors, tracedHydraulics))
                return null;

            ManualGearbox model;
            try
            {
                model = new ManualGearbox(boxRatios, maxTransition);
            }
            catch (ArgumentException)
            {
                return null;
            }

            Port rpmPort;
            Port maxRpmPort = null;
            Port idleNormPort = null;
            float fixedMax = 1000f;
            float fixedIdle = 300f;
            var sensors = new List<ThermalSensor>();

            if (direct != null)
            {
                rpmPort = direct.engineRpm;
                maxRpmPort = direct.engineRpmMaxReadOut;
                idleNormPort = direct.engineIdleRpmNormalizedReadOut;
                var thresh = DirectOverheatThresholdField?.GetValue(direct) is float th && th > 50f ? th : 110f;
                if (direct.temperature != null && direct.temperature.IsConnected)
                    sensors.Add(new ThermalSensor(direct.temperature, thresh));
            }
            else
            {
                rpmPort = directDrive.engineRpmReadOut;
                fixedMax = directDrive.engineRpmMax;
                fixedIdle = directDrive.engineRpmIdle;
                var thresh = directDrive.overheatingThreshold > 50f ? directDrive.overheatingThreshold : 110f;
                if (directDrive.temperature != null && directDrive.temperature.IsConnected)
                    sensors.Add(new ThermalSensor(directDrive.temperature, thresh));
            }

            foreach (var ht in tracedHydraulics)
            {
                if (ht.temperature != null && ht.temperature.IsConnected)
                {
                    var thresh = ht.overheatingThreshold > 50f ? ht.overheatingThreshold : 120f;
                    sensors.Add(new ThermalSensor(ht.temperature, thresh));
                }
            }

            return new ManualGearboxRig(
                loco,
                boxes,
                model,
                rpmPort,
                maxRpmPort,
                idleNormPort,
                fixedMax,
                fixedIdle,
                radius,
                traction.wheelRpmExtIn,
                fixedFactors.ToArray(),
                sensors.ToArray());
        }

        private static bool TraceDrivetrainRpm(
            PortReference engineShaftRef,
            Port wheelRpmPort,
            HashSet<SmoothTransmission> pairedTransmissions,
            Dictionary<Port, SimComponent> ownerByPort,
            List<FixedFactor> fixedFactors,
            List<HydraulicTransmission> tracedHydraulics)
        {
            if (engineShaftRef == null || !engineShaftRef.IsConnected)
                return false;
            var root = ReferencedPort(engineShaftRef);
            if (root == null)
                return false;

            var visitedPorts = new HashSet<Port>();
            var visitedBoxes = new HashSet<SmoothTransmission>();
            var wheelVisits = 0;

            bool Walk(Port port, bool inverted)
            {
                if (port == null || !visitedPorts.Add(port))
                    return false;

                if (ReferenceEquals(port, wheelRpmPort))
                {
                    if (inverted)
                        return false;
                    wheelVisits++;
                    return true;
                }

                if (!ownerByPort.TryGetValue(port, out var owner))
                    return false;

                if (owner is SmoothTransmission st && ReferenceEquals(port, st.gearRatioReadOut))
                {
                    if (inverted || !pairedTransmissions.Contains(st) || !visitedBoxes.Add(st))
                        return false;
                    return true;
                }

                if (owner is HydraulicTransmission ht && ReferenceEquals(port, ht.turbineRpmReadOut))
                {
                    if (inverted || ht.outputShaftRpm == null || !ht.outputShaftRpm.IsConnected)
                        return false;
                    if (!tracedHydraulics.Contains(ht))
                        tracedHydraulics.Add(ht);
                    if (ht.gearRatioReadOut != null)
                        fixedFactors.Add(new FixedFactor(ht.gearRatioReadOut, false));
                    return Walk(ReferencedPort(ht.outputShaftRpm), false);
                }

                if (owner is ConfigurableMultiplier mul && ReferenceEquals(port, mul.mulReadOut))
                {
                    if (mul.aReader == null || !mul.aReader.IsConnected || mul.bReader == null || !mul.bReader.IsConnected)
                        return false;
                    return Walk(ReferencedPort(mul.aReader), inverted ^ mul.invertA)
                        && Walk(ReferencedPort(mul.bReader), inverted ^ mul.invertB);
                }

                if (owner is TransmissionFixedGear fg && ReferenceEquals(port, fg.gearRatioReadOut))
                {
                    var r = port.Value;
                    if (float.IsNaN(r) || float.IsInfinity(r) || Mathf.Abs(r) <= 1e-4f)
                        return false;
                    fixedFactors.Add(new FixedFactor(port, inverted));
                    return true;
                }

                if (owner is ConfigurablePort || owner is ConfigurablePorts)
                {
                    var r = port.Value;
                    if (float.IsNaN(r) || float.IsInfinity(r) || Mathf.Abs(r) <= 1e-4f)
                        return false;
                    fixedFactors.Add(new FixedFactor(port, inverted));
                    return true;
                }

                return false;
            }

            if (!Walk(root, false))
                return false;

            return wheelVisits == 1 && visitedBoxes.Count == pairedTransmissions.Count;
        }

        /// <summary>The Core gearbox model (for logging and self-test inspection).</summary>
        public ManualGearbox Model => gearbox;

        /// <summary>Whether power is currently cut by the gearbox (Cutting, Shifting, or Faulted).</summary>
        public bool Busy => gearbox.Busy;

        /// <summary>Whether a gear shift timed out without sim confirmation.</summary>
        public bool Faulted => gearbox.Phase == GearboxPhase.Faulted;

        /// <summary>Whether any gearbox is currently in a zero-ratio neutral position.</summary>
        public bool InNeutral
        {
            get
            {
                for (var i = 0; i < boxes.Length; i++)
                    currentNotches[i] = Mathf.RoundToInt(boxes[i].Input.gearReadOut.Value);
                return gearbox.CombinedRatio(currentNotches) <= 0;
            }
        }

        /// <summary>
        /// True when the gearbox is cutting power now or will immediately cut power
        /// on this tick (already busy, in neutral, waiting for an external transition
        /// to settle, or standing in a higher gear before downshifting to 1st).
        /// </summary>
        public bool WillCutPower(double speed, bool standing)
        {
            if (Busy)
                return true;
            var changing = false;
            var actualRatio = 1.0;
            for (var i = 0; i < boxes.Length; i++)
            {
                currentNotches[i] = Mathf.RoundToInt(boxes[i].Input.gearReadOut.Value);
                var st = boxes[i].Transmission;
                var boxRatio = st.gearRatioReadOut.Value;
                currentBoxRatios[i] = boxRatio;
                actualRatio *= boxRatio;
                if (st.gearChangeInProgressReadOut.Value > 0.5f)
                    changing = true;
            }
            if (gearbox.CombinedRatio(currentNotches) <= 0)
                return true;
            if (!gearbox.IsSettled(currentNotches, currentBoxRatios, actualRatio, changing))
                return true;
            var absWheelRpm = Math.Abs(wheelRpmPort.Value);
            var rollingWheelRpm = Math.Abs(speed) / (2.0 * Math.PI * wheelRadius) * 60.0;
            var safeWheelRpm = Math.Max(absWheelRpm, rollingWheelRpm);
            if (gearbox.WouldShiftAtStand(currentNotches, speed, standing, safeWheelRpm, ReadFixedRatio(), ReadMaxRpm()))
                return true;
            return false;
        }

        /// <summary>
        /// Safe drivetrain speed limit, m/s: caps top-gear speed safely below
        /// redline (and caps speed further while rolling in neutral so top gear
        /// can safely engage once slowed).
        /// </summary>
        public double MaxSafeSpeedMs
        {
            get
            {
                var maxRpm = ReadMaxRpm();
                var fixedRatio = ReadFixedRatio();
                var rpmLimit = gearbox.SafeWheelRpmLimit(maxRpm, fixedRatio, InNeutral);
                return rpmLimit > 0 ? rpmLimit / 60.0 * (2.0 * Math.PI * wheelRadius) : 0;
            }
        }

        /// <summary>
        /// Highest normalized temperature across all connected drivetrain heat
        /// sources (engine and traced hydraulic transmission), mapped onto
        /// <see cref="ControlTuning.MotorEaseFrom"/>'s 100..115 °C band relative
        /// to each component's own overheating threshold.
        /// </summary>
        public float ThermalHeat
        {
            get
            {
                var worst = 0f;
                for (var i = 0; i < thermalSensors.Length; i++)
                {
                    var s = thermalSensors[i];
                    if (s.Temperature == null || !s.Temperature.IsConnected)
                        continue;
                    var t = s.Temperature.Value;
                    var mapped = Mathf.Max(0f, t + (115f - s.Threshold));
                    if (mapped > worst)
                        worst = mapped;
                }
                return worst;
            }
        }

        /// <summary>One-line summary for the log when a session starts.</summary>
        public string Summary()
        {
            var max = ReadMaxRpm();
            var idle = ReadIdleRpm(max);
            var first = gearbox.Ladder[0].Ratio;
            var top = gearbox.Ladder[gearbox.Ladder.Count - 1].Ratio;
            return $"{boxes.Length} box{(boxes.Length == 1 ? "" : "es")}, {gearbox.Ladder.Count} gears ({first:F1}..{top:F1}), idle {idle:F0} / max {max:F0} RPM, top cap {MaxSafeSpeedMs * 3.6:F0} km/h";
        }

        /// <summary>Notifies all gear lever hands when the cab loads or unloads.</summary>
        public void CabStateChanged(bool loaded, float settleUntil)
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                if (loaded)
                    boxes[i].Hand.CabLoaded(settleUntil);
                else
                    boxes[i].Hand.CabGone();
            }
        }

        /// <summary>Settles any cab-load or expected-notch-snap changes on the gear levers.</summary>
        public void SettleCab(float now, ref System.Text.StringBuilder said)
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                var moved = boxes[i].Hand.Settle(now);
                if (moved == null)
                    continue;
                said = said == null ? new System.Text.StringBuilder() : said.Append(", ");
                said.Append(boxes[i].Name).Append(' ').Append(moved);
            }
        }

        /// <summary>The name of a gear lever moved by someone else since the engineer set it, or null.</summary>
        public string MovedByAnother(float now)
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                if (boxes[i].Hand.TakenByPlayer(now))
                    return boxes[i].Name;
            }
            return null;
        }

        /// <summary>Movement description for <see cref="MovedByAnother"/>.</summary>
        public string Movement(string name)
        {
            for (var i = 0; i < boxes.Length; i++)
            {
                if (boxes[i].Name == name)
                    return boxes[i].Hand.Movement;
            }
            return null;
        }

        /// <summary>Releases all tracked gear hands and cancels any pending shift.</summary>
        public void Release()
        {
            lastStep = float.NaN;
            faultLogged = false;
            gearbox.Reset();
            for (var i = 0; i < boxes.Length; i++)
                boxes[i].Hand.Release();
        }

        /// <summary>
        /// Evaluates the gearbox for this tick, moves gear levers only after
        /// every throttle and dynamic brake reader confirms exact zero, and
        /// returns whether power and retarder must stay cut (plus the post-shift
        /// throttle ramp scale).
        /// </summary>
        public GearboxOutput Step(
            float actualThrottle,
            float actualDynamic,
            float wantThrottle,
            float wantDynamic,
            double speed,
            bool standing,
            bool slipping,
            float now)
        {
            var dt = float.IsNaN(lastStep) ? 0f : Mathf.Clamp(now - lastStep, 0f, 1f);
            lastStep = now;

            var changing = false;
            var simThrottle = actualThrottle;
            var simDynamic = actualDynamic;
            var actualRatio = 1.0;
            for (var i = 0; i < boxes.Length; i++)
            {
                boxes[i].Hand.AdoptIfUnseen();
                currentNotches[i] = Mathf.RoundToInt(boxes[i].Input.gearReadOut.Value);
                var st = boxes[i].Transmission;
                var boxRatio = st.gearRatioReadOut.Value;
                currentBoxRatios[i] = boxRatio;
                actualRatio *= boxRatio;
                if (st.gearChangeInProgressReadOut.Value > 0.5f)
                    changing = true;
                if (st.throttleReader != null && st.throttleReader.IsConnected)
                    simThrottle = Mathf.Max(simThrottle, st.throttleReader.Value);
                if (st.retarderReader != null && st.retarderReader.IsConnected)
                    simDynamic = Mathf.Max(simDynamic, st.retarderReader.Value);
            }

            var maxRpm = ReadMaxRpm();
            var idleRpm = ReadIdleRpm(maxRpm);
            var absWheelRpm = Math.Abs(wheelRpmPort.Value);
            var rollingWheelRpm = Math.Abs(speed) / (2.0 * Math.PI * wheelRadius) * 60.0;
            var fixedRatio = ReadFixedRatio();

            var prevPhase = gearbox.Phase;
            var output = gearbox.Update(new GearboxInput
            {
                Dt = dt,
                EngineRpm = engineRpmPort != null ? engineRpmPort.Value : 0.0,
                IdleRpm = idleRpm,
                MaxRpm = maxRpm,
                AbsWheelRpm = absWheelRpm,
                RollingWheelRpm = rollingWheelRpm,
                FixedRatio = fixedRatio,
                CurrentActualRatio = actualRatio,
                CurrentBoxRatios = currentBoxRatios,
                ActualThrottle = simThrottle,
                ActualDynamic = simDynamic,
                WantThrottle = wantThrottle,
                WantDynamic = wantDynamic,
                Speed = Math.Abs(speed),
                Standing = standing,
                Slipping = slipping,
                GearChanging = changing,
                CurrentNotches = currentNotches,
            });

            if (output.ShiftFailed)
            {
                if (!faultLogged && loco != null)
                {
                    faultLogged = true;
                    Main.Warn($"{loco.ID}: manual gearbox shift did not confirm in time; holding power off until gears settle");
                }
            }
            else
            {
                faultLogged = false;
            }

            if (output.WriteGears && output.TargetNotches != null)
            {
                var changedAny = false;
                for (var i = 0; i < boxes.Length; i++)
                {
                    var before = boxes[i].Hand.Value;
                    boxes[i].Hand.SetNotch(output.TargetNotches[i], gearbox.GearCount(i), now);
                    if (Mathf.Abs(boxes[i].Hand.Value - before) > 0.01f)
                        changedAny = true;
                }

                if (changedAny || prevPhase != GearboxPhase.Shifting)
                {
#if !PUBLIC_RELEASE
                    var logShift = Main.Settings.LogRoutes || Diagnostics.SelfTest.Requested;
#else
                    var logShift = Main.Settings.LogRoutes;
#endif
                    if (logShift && loco != null && changedAny)
                        Main.Log($"{loco.ID}: shifted to {FormatNotches(output.TargetNotches)} (ratio {gearbox.CombinedRatio(output.TargetNotches):F1}, {Math.Abs(speed) * 3.6:F1} km/h, {(engineRpmPort != null ? engineRpmPort.Value : 0f):F0} RPM)");
                }
            }

            return output;
        }

        private double ReadFixedRatio()
        {
            var ratio = 1.0;
            for (var i = 0; i < fixedFactors.Length; i++)
            {
                var v = Math.Abs((double)fixedFactors[i].Port.Value);
                if (v > 0.0 && !double.IsNaN(v) && !double.IsInfinity(v))
                    ratio *= fixedFactors[i].Invert ? 1.0 / v : v;
            }
            return ratio;
        }

        private double ReadMaxRpm()
        {
            if (engineMaxRpmPort != null && engineMaxRpmPort.Value > 1f)
                return engineMaxRpmPort.Value;
            return fixedMaxRpm > 1f ? fixedMaxRpm : 1000.0;
        }

        private double ReadIdleRpm(double maxRpm)
        {
            if (engineIdleRpmNormalizedPort != null && engineIdleRpmNormalizedPort.Value > 0.01f)
                return engineIdleRpmNormalizedPort.Value * maxRpm;
            return fixedIdleRpm > 0f ? fixedIdleRpm : maxRpm * 0.3;
        }

        private string FormatNotches(int[] notches)
        {
            if (notches.Length == 1)
                return $"gear {notches[0]}";
            var parts = new string[notches.Length];
            for (var i = 0; i < notches.Length; i++)
                parts[i] = (notches[i] + 1).ToString();
            return string.Join("-", parts);
        }
    }
}
