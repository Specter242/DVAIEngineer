using System;
using System.Collections.Generic;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using DV.ECS.Train;
using DV.MultipleUnit;
using DV.Simulation.Controllers;
using DV.ThingTypes;
using DV.Utils;
using LocoSim.Implementations;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>
    /// One loco under an AI engineer: reads its consist each tick into the
    /// engineer's terms (the two outer couplers on the network, the way out
    /// of the train at each, speed toward end A), applies what the engineer
    /// decides, and carries out couplings and cuts. End A is the trainset's
    /// first car's outer coupler, end B its last car's.
    /// </summary>
    internal sealed partial class Session
    {
        private const float StartRetrySeconds = 22f;
        private const float ColdStartCrankSeconds = 18f;

        /// <summary>How many times a shut-down loco is started before the engineer gives it up.</summary>
        private const int StartTries = 3;

        /// <summary>A tick slower than this is logged: a route search that should move off the main thread.</summary>
        private const double SlowTickMs = 4;

        private readonly World world;
        private float lastTick;
        private float lastStartAttempt = float.NegativeInfinity;
        private float crankingUntil = float.NegativeInfinity;
        private int startAttempts;
        private bool standing;
        internal readonly FleetWatch Fleet = new FleetWatch();
        private bool fuseTold;
        private bool easedNoted;
        private bool prepared;

        // Left standing on hold without its engine or air: on its hand brake until it can set off with air to stop by.
        private bool parkedCold;

        // 5 bar as the gauge reads it; the game counts from vacuum.
        private bool LowOnAir => Loco.brakeSystem != null && Loco.brakeSystem.hasCompressor
            && Loco.brakeSystem.mainReservoirPressure < 6f;
        private bool keeping;
        private readonly WhistleDirector whistleDirector = new WhistleDirector();
        private readonly WhistlePlayer whistlePlayer = new WhistlePlayer();
        private bool hornCommanded;

#if !PUBLIC_RELEASE
        /// <summary>Driving whistle signals sounded by this session (for the self-test).</summary>
        internal readonly List<(float Time, DrivingSignal Signal)> WhistleHistoryForTest = new List<(float, DrivingSignal)>();

        /// <summary>Total seconds the AI engineer commanded sand on across all sessions (for the self-test).</summary>
        internal static double SandSecondsForTest;

        // Sample the commands on driving ticks. A brief take-up can fall
        // entirely between the grade test's half-second physics samples.
        internal bool TookUpPowerForTest;
#endif

        public Session(TrainCar loco, World world, EngineerSettings settings)
        {
            Loco = loco;
            this.world = world;
            Engineer = new Engineer(settings);
            Conductor = new Conductor(settings);
            Controls = new LocoControls(loco);
            lastTick = Time.time;
            Gearbox = ManualGearboxRig.For(loco);
            Controls.Gearbox = Gearbox;
            Unsupported = WhyUnsupported(loco, Gearbox);
            Steam = SteamCrew.For(loco);
            Controls.Steam = Steam != null;
            if (Steam != null)
                Steam.PlayerFires = Main.Settings.PlayerFiresNewEngineers;
            Motors = TractionMotors.For(loco);
            Thermal = Motors == null && Gearbox == null && Steam == null ? DrivetrainThermal.For(loco) : null;
        }

        /// <summary>A steam loco's fire, water, and cylinder cocks; null for any other loco.</summary>
        public SteamCrew Steam { get; }

        /// <summary>A loco's traction motors; null for one without.</summary>
        public TractionMotors Motors { get; }

        /// <summary>Normalized hydraulic/engine thermal watch for locos without traction motors or manual gearboxes (e.g. DH4); null otherwise.</summary>
        public DrivetrainThermal Thermal { get; }

        /// <summary>A diesel-mechanical loco's manual gearbox(es); null for one without.</summary>
        public ManualGearboxRig Gearbox { get; }

        /// <summary>Whether this session is currently mid-blast on a driving whistle/horn signal.</summary>
        public bool WhistleActive => whistlePlayer.Active;

        /// <summary>
        /// Drives the loco's horn/whistle while a driving signal is active, called from
        /// <see cref="Host"/> only when <see cref="WhistleActive"/> is true (zero per-frame
        /// cost while quiet). Holds the horn on each frame during a blast so spring-back
        /// steam cords stay pulled, and releases once on gaps and completion.
        /// </summary>
        public void TickWhistle(float now)
        {
            if (Loco == null || !Controls.HasHorn || Helper != null || Engineer.Mode == EngineerMode.Off
                || (Main.Settings != null && !Main.Settings.WhistleSignals))
            {
                CancelWhistle();
                return;
            }
            var on = whistlePlayer.Sample(now, out var finished);
            if (on)
            {
                Controls.SetHorn(1f);
                hornCommanded = true;
            }
            else if (hornCommanded || finished)
            {
                Controls.SetHorn(0f);
                hornCommanded = false;
            }
        }

        /// <summary>Immediately stops any active driving whistle/horn signal and releases the control.</summary>
        public void CancelWhistle()
        {
            whistlePlayer.Cancel();
            if (hornCommanded)
            {
                hornCommanded = false;
                if (Loco != null)
                {
                    try
                    {
                        Controls.SetHorn(0f);
                    }
                    catch (Exception e)
                    {
                        Main.Warn($"{Name}: couldn't release its horn: {e.GetBaseException().Message}");
                    }
                }
            }
        }

        /// <summary>Working as a helper on a doubleheaded train, from the lead's whistle/horn and levers; null otherwise.</summary>
        public Helper Helper { get; private set; }

        private readonly List<TrainCar> helperMuGroup = new List<TrainCar>(4);
        private readonly Dictionary<TrainCar, (TractionMotors Motors, DrivetrainThermal Thermal)> partnerSensors =
            new Dictionary<TrainCar, (TractionMotors, DrivetrainThermal)>();
        private float lastMuStartAttempt = float.NegativeInfinity;

        /// <summary>Whether the UI should offer to make <paramref name="loco"/> a helper to <paramref name="lead"/>.</summary>
        public static bool CanOfferHelper(TrainCar loco, TrainCar lead)
        {
            if (loco == null || lead == null || lead == loco || lead.trainset == null || lead.trainset != loco.trainset)
                return false;
            var existing = Host.SessionFor(loco, false);
            if (existing != null && existing.Unsupported != null)
                return false;
            if (MultipleUnitLink.AreLinked(loco, lead))
                return false;
            var tx = MultipleUnitLink.WirelessTransmitterOf(loco);
            if (tx != null && tx != loco)
                return false;
            if (Host.MuHelperFor(loco) != null)
                return false;
            return true;
        }

        /// <summary>
        /// Makes this loco the helper on the train the player drives from
        /// <paramref name="lead"/>; returns why it can't, or null.
        /// </summary>
        public string SetHelper(TrainCar lead)
        {
            if (Unsupported != null)
                return $"{Name} {Unsupported}";
            if (!Controls.Usable)
                return "its controls can't be worked from here";
            if (lead == null || lead == Loco || lead.trainset == null || lead.trainset != Loco.trainset)
                return "it must be coupled in the train you drive";
            if (MultipleUnitLink.AreLinked(Loco, lead))
                return $"it is already linked in MU with {lead.ID} (disconnect the MU cable or wireless channel first)";
            var tx = MultipleUnitLink.WirelessTransmitterOf(Loco);
            if (tx != null && tx != Loco)
                return $"it is controlled wirelessly by {tx.ID} (make {tx.ID} the helper instead)";
            var muHelper = Host.MuHelperFor(Loco);
            if (muHelper != null && muHelper != Loco)
                return $"{muHelper.ID} is already helping for this MU group";
            var helper = new Helper(this, lead);
            if (!helper.HasLevers)
                return $"{lead.ID} has no throttle or reverser levers it can read";
            if (!helper.HasWhistle)
                return $"{lead.ID} has no whistle or horn it can hear";
            Stop(secure: false);
            if (Conductor.State != ConductorState.None)
                StandConductorDown("this locomotive is now the helper. Plan from the lead cab");
            // Release handbrakes on the helper and any MU'd partner locos behind it so they don't drag.
            MultipleUnitLink.CollectGroup(Loco, helperMuGroup);
            for (var i = 0; i < helperMuGroup.Count; i++)
                helperMuGroup[i]?.SimController?.controlsOverrider?.Handbrake?.Set(0f);
            Helper = helper;
            Engineer.SetHelper(helper.Status);
            AssignmentSaves.Accepted(this);
            RecordEvent($"Helping {lead.ID}");
            Host.Wake(this);
            Main.Notify($"AI engineer: {Name} is your helper on {lead.ID}'s train: two long to go, one short to stop, three short (standing) to back up; it answers two short.");
            Main.Log($"{Name}: helper to {lead.ID}, {(Vector3.Dot(Loco.transform.forward, lead.transform.forward) > 0 ? "facing the same way" : "facing the other way")}; {(helperMuGroup.Count > 1 ? $"MU group of {helperMuGroup.Count}; " : "")}whistle/horn heard from {helper.HeardFrom}");
            return null;
        }

        private bool steamNoted;

        /// <summary>The slowest engineer tick since the game started, ms.</summary>
        public static double SlowestTickMs { get; private set; }

        public TrainCar Loco { get; }

        public Engineer Engineer { get; }

        /// <summary>The player's conductor, when it is on this loco's train (<see cref="ConductorDesk"/>).</summary>
        public Conductor Conductor { get; }

        /// <summary>Whether the conductor is following the train: it then wants ticks and the cars' places.</summary>
        public bool ConductorWorking => Conductor.State == ConductorState.Executing;

        public LocoControls Controls { get; }

        /// <summary>Why this loco can't be driven yet; null if it can.</summary>
        public string Unsupported { get; }

        /// <summary>When this session next ticks, in Time.time.</summary>
        public float NextTick { get; set; }

        /// <summary>The last state read, for the windows.</summary>
        public TrainState State { get; private set; }

        public bool HasState { get; private set; }

        public string Name => Loco != null ? Loco.ID : "(gone)";

        /// <summary>The engineer's last note, as told to the player (the note itself is cleared once told).</summary>
        public string LastNote { get; private set; }

        /// <summary>The engineer's last logged note, not told to the player.</summary>
        public string LastLogged { get; private set; }

        /// <summary>A loco, tender, or slug: what moves a train, not what it carries.</summary>
        public static bool IsPower(TrainCar car) =>
            car != null && (car.IsLoco || CarTypes.IsAnyLocomotiveOrTender(car.carLivery) || CarTypes.IsSlug(car.carLivery));

        /// <summary>The loco's power, or a caboose: what rides with the loco through a job run (<see cref="TrainMakeup.RidingWithLoco"/>).</summary>
        public static bool RidesWithLoco(TrainCar car) => IsPower(car) || (car != null && car.IsCaboose);

        /// <summary>Whether this game holds the loco's train under DvMp while the engineer works (MultiplayerGate.KeepTrain).</summary>
        internal bool TrainHeld;

        /// <summary>
        /// Whether the engineer has nothing to do but hold the train:
        /// standing on hold, with no orders, waiting for release, or at a warehouse
        /// machine. It is then looked in on once a second, and the cars
        /// aren't scanned on its account.
        /// </summary>
        public bool Idle => standing && (Paused || Engineer.Mode == EngineerMode.Waypoints && (WaitingForRelease
            || (Engineer.Queue.Count == 0 || DeferredHead) && (Jobs == null || Jobs.WaitingOnPlayer) && Sort == null));

        // These waits observe only an explicit release or another order's outcome.
        // The head is removed on its own tick, before any following move can start; a job or
        // yard run queued behind the wait has nothing to do until then either.
        private bool WaitingForRelease => !DeferredHead
            && (Engineer.Reason == EngineerReason.ScheduledWait || Engineer.Reason == EngineerReason.WaitImpossible)
            && Engineer.Queue.Count != 0 && Engineer.Queue[0].WaitCondition?.CanSleep == true;

        private TrainCar[] pausedCars;
        public bool Paused => Engineer.Paused;
        public bool CanPause => !Paused && Host.OwnsRoute(Engineer.Mode) && Loco != null && Loco.trainset != null
            && (Engineer.Mode != EngineerMode.Waypoints || Engineer.Queue.Count > 0 || Jobs != null || Sort != null);

        public string Pause()
        {
            if (!MultiplayerGate.MayDriveLoco(Loco) || !CanPause || !Engineer.Pause())
                return "No active engineer to hold";
            pausedCars = Loco.trainset.cars.ToArray();
            RecordEvent("Hold requested");
            Fleet.Observe(Time.time, Engineer.Reason, Engineer.Status, true, false, standing, false);
            assignment?.ResetRouteWait();
            Host.Wake(this);
            return null;
        }

        public string Resume()
        {
            if (!MultiplayerGate.MayDriveLoco(Loco) || !Paused || Loco == null || Loco.trainset == null)
                return "No held engineer to resume";
            var cars = Loco.trainset.cars;
            if (pausedCars == null || cars.Count != pausedCars.Length)
                return "Train changed during the hold. Cancel orders and assign again";
            for (var i = 0; i < cars.Count; i++)
                if (cars[i] == null || cars[i] != pausedCars[i] || cars[i].derailed)
                    return "Train changed during the hold. Cancel orders and assign again";
            world.ScanCars();
            if (world.Occupancy.ScanIncomplete)
                return "Car positions unavailable. Try again shortly";
            var state = Read();
            if (!state.OnTrack)
                return "The train must be on the rails before resuming";
            if (!Engineer.TryResume(state, world))
                return "Wait for the train to stop before resuming";
            RecordEvent("Resumed");
            pausedCars = null;
            Host.Wake(this);
            return null;
        }

        /// <summary>The player at this loco's controls: aboard its train (or in the helper's own cab while helping), or holding a remote paired to it.</summary>
        private bool PlayerAtControls()
        {
            var car = PlayerManager.Car;
            if (car != null)
            {
                if (Engineer.Mode == EngineerMode.Helper)
                {
                    if (car == Loco)
                        return true;
                }
                else if (car.trainset != null && car.trainset == Loco.trainset)
                {
                    return true;
                }
            }
            var remote = Loco.SimController != null ? Loco.SimController.remoteController : null;
            return remote != null && remote.IsPaired;
        }

        /// <summary>Whether the player is where a throttle of this train is: aboard a loco of it, or holding a remote paired to it.</summary>
        private bool PlayerByLevers()
        {
            var car = PlayerManager.Car;
            return (car != null && car.IsLoco && car.trainset != null && car.trainset == Loco.trainset)
                || Loco.SimController?.remoteController?.IsPaired == true;
        }

        /// <summary>
        /// Ends whatever the engineer is doing and holds the train where it
        /// is, the engineer still on it: its orders gone, and any jobs it
        /// was working handed back. (Emptying the queue alone reads to a job
        /// run as its last order done, and it sets off on the next.)
        /// </summary>
        public void StopHere() => CancelWork(false);

        private void CancelWork(bool keepHold)
        {
            CancelRescue();
            EndDepot();
            if (Helper != null)
            {
                // The player still owns the lead's automatic brake.
                LeaveHelper();
                return;
            }
            CancelAssignment("you stopped it");
            if (keepHold)
                Engineer.ClearQueue();
            else
            {
                Engineer.CancelOrders();
                RecordEvent("Orders canceled");
                pausedCars = null;
                Host.Wake(this);
            }
            if (Engineer.Mode != EngineerMode.Off)
                Engineer.SetWaypoints();
        }

        /// <summary>Release the helper and its MU cutouts before any independent driving mode.</summary>
        public void LeaveHelper()
        {
            CancelRescue();
            if (Helper != null)
                Stop(secure: true);
        }

        /// <summary>All player waypoint commands, including radio and service orders.</summary>
        public void GiveOrder(Waypoint order, bool after)
        {
            EndDepot();
            RecordEvent($"{(after ? "Queued" : "Ordered")} {order.Label ?? order.Action.ToString()}");
            Host.Wake(this);
            nextKeepPickups = 0;
            LeaveHelper();
            if (!after)
            {
                if (Jobs != null || Sort != null)
                    CancelWork(true);
                Engineer.GoTo(order);
                AssignmentSaves.Accepted(this);
                return;
            }
            var deferred = assignment?.Orders.Later;
            if (deferred != null)
                deferred.Append(Engineer, order);
            else
                Engineer.Enqueue(order);
            AssignmentSaves.Accepted(this);
        }

        private bool DeferredHead => assignment?.Orders.Later.AtHead(Engineer) == true;

        /// <summary>Removes one order; if a job or sort run put it there, the run ends with it (it can't carry on round a hole in its plan).</summary>
        public void RemoveOrder(int index)
        {
            if (index < 0 || index >= Engineer.Queue.Count)
                return;
            if (Rescuing || assignment?.Orders.Owns(Engineer.Queue[index]) == true)
            {
                StopHere();
                return;
            }
            Engineer.RemoveAt(index);
        }

        /// <summary>Whether Road and Yard moves head toward the loco's own front.</summary>
        public bool MoveForward { get; private set; } = true;

        /// <summary>
        /// Which consist end lies ahead of the loco's front, read live: a
        /// coupling can make either end A.
        /// </summary>
        public ConsistEnd FrontEnd
        {
            get
            {
                var set = Loco != null ? Loco.trainset : null;
                if (set == null)
                    return ConsistEnd.A;
                return FrontLeadsTo(Loco) == set.GetEndmost(true) ? ConsistEnd.A : ConsistEnd.B;
            }
        }

        public void Dispose()
        {
            Conductor.StandDown();
            Stop(secure: false);
        }

        private int? conductorTrain;

        /// <summary>
        /// A tick of the conductor: reads the train, and tells the player
        /// what it has to say. It goes nowhere near the engineer's path, which
        /// starts engines, releases brakes, and works the controls. Whatever
        /// goes wrong here stands the conductor down and leaves the train alone.
        /// </summary>
        public void TickConductor(float now)
        {
            var dt = Mathf.Clamp(now - lastTick, 0f, 1f);
            lastTick = now;
            try
            {
                if (Loco == null)
                    return;
                if (!MultiplayerGate.MayDriveLoco(Loco))
                {
                    StandConductorDown(MultiplayerGate.Refusal);
                    return;
                }
                var state = Read();
                // A coupling or a cut gives the train a new id: its switch holds go with it.
                if (conductorTrain.HasValue && state.Owner != 0 && conductorTrain.Value != state.Owner)
                    world.HandOn(conductorTrain.Value, state.Owner);
                if (state.Owner != 0)
                    conductorTrain = state.Owner;
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var route = Conductor.Route;
                Conductor.Tick(dt, state, world);
                var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                SlowestTickMs = Math.Max(SlowestTickMs, ms);
                if (ms > SlowTickMs)
                    Main.Warn($"{Name}: conductor tick took {ms:F1} ms ({(Conductor.Route != route ? "planned a route" : "no new route")})");
                while (Conductor.TryTakeNotice(out var call))
                    Main.Notify($"Conductor: {ConductorDesk.Say(Conductor, call)}.");
            }
            catch (Exception e)
            {
                Main.Error($"The conductor on {Name} failed and has stood down", e);
                StandConductorDown("it hit an error");
            }
        }

        /// <summary>Stands the conductor down and says why.</summary>
        public void StandConductorDown(string why)
        {
            Conductor.StandDown();
            conductorTrain = null;
            Main.Notify($"Conductor: stood down: {why}.");
        }

        /// <summary>Runs at a set speed toward the loco's front, or its back.</summary>
        public void SetRoad(bool forward, double speed)
        {
            EndDepot();
            LeaveHelper();
            if (assignment != null)
                CancelWork(true);
            MoveForward = forward;
            Engineer.SetRoad(forward ? FrontEnd : FrontEnd.Other(), speed);
            AssignmentSaves.Accepted(this);
            Host.Wake(this);
        }

        /// <summary>One car length for Yard moves, as Railroader counts it (40 ft), m.</summary>
        public const double CarLength = 12.2;

        /// <summary>Moves a distance toward the loco's front, or its back.</summary>
        public void SetYard(bool forward, double distance)
        {
            EndDepot();
            LeaveHelper();
            if (assignment != null)
                CancelWork(true);
            MoveForward = forward;
            Engineer.SetYard(forward ? FrontEnd : FrontEnd.Other(), distance);
            AssignmentSaves.Accepted(this);
            RecordEvent($"{(forward ? "Ahead" : "Back")} {distance:F0} m");
            Host.Wake(this);
        }

        /// <summary>
        /// The engineer lets go. Unless the player took the controls, the
        /// loco is left safe first (power off, brakes on), so a train it was
        /// driving doesn't run on with no one watching.
        /// </summary>
        public void Stop(bool secure)
        {
            CancelRescue();
            EndDepot();
            Fleet.Reset();
            var wasOn = Engineer.Mode != EngineerMode.Off;
            if (wasOn)
            {
                RecordEvent(secure ? "Engineer stood down" : "Engineer released the controls");
                history.ResetReason();
            }
            var helping = Helper != null;
            pausedCars = null;
            Engineer.SetOff();
            Helper?.Release();
            Helper = null;
            partnerSensors.Clear();
            try
            {
                Steam?.Release();
            }
            catch (Exception e)
            {
                Main.Warn($"{Name}: its fireman couldn't be stood down: {e.GetBaseException().Message}");
            }
            try
            {
                // The train first: nothing after this may leave it under power. A helper shuts off and
                // brakes itself only: the train's brake is the lead's.
                if (Loco != null && secure && wasOn && Controls.Usable)
                {
                    if (helping)
                        Controls.SecureHelper(Time.time);
                    else
                        Controls.Secure(Time.time);
                }
            }
            finally
            {
                CancelWhistle();
                whistleDirector.Reset();
                ReleaseStarter();
                Controls.Release();
                Keep(false);
                pickupAir = null;
                prepared = false;
                parkedCold = false;
                airStuck = false;
                airRoseAt = float.NaN;
                standing = false;
                startAttempts = 0;
                CancelAssignment("the engineer was stopped");
                if (helping && !joiningRescue && Controls.RescueValveIsolated)
                    Main.Notify($"AI engineer: {Name} is still coupled with its brake valve cut out. It is cut in again when you uncouple it.");
            }
        }

        /// <summary>
        /// Ref-counted <see cref="TrainCar.preventDelete"/> protection shared across all sessions
        /// and yard sorts so overlapping holders never release protection early or leak it stuck on.
        /// </summary>
        internal static class CarProtection
        {
            private static readonly Dictionary<TrainCar, int> holds = new Dictionary<TrainCar, int>();
            private static readonly Dictionary<TrainCar, bool> original = new Dictionary<TrainCar, bool>();

            public static void Acquire(TrainCar car)
            {
                if (car == null)
                    return;
                if (!holds.TryGetValue(car, out var count) || count <= 0)
                {
                    original[car] = car.preventDelete;
                    holds[car] = 1;
                    car.preventDelete = true;
                }
                else
                {
                    holds[car] = count + 1;
                    car.preventDelete = true;
                }
            }

            public static void Release(TrainCar car)
            {
                if (ReferenceEquals(car, null) || !holds.TryGetValue(car, out var count))
                    return;
                count--;
                if (count <= 0)
                {
                    holds.Remove(car);
                    if (original.TryGetValue(car, out var was))
                    {
                        original.Remove(car);
                        if (car != null)
                            car.preventDelete = was;
                    }
                }
                else
                {
                    holds[car] = count;
                }
            }

            public static void ResetForUnload()
            {
                holds.Clear();
                original.Clear();
            }
        }

        /// <summary>
        /// While driving, the loco is kept from the game's clean-up, which
        /// deletes an unattended loco more than 4 km from the player.
        /// </summary>
        private void Keep(bool keep)
        {
            if (keep == keeping || Loco == null)
                return;
            keeping = keep;
            if (keep)
            {
                CarProtection.Acquire(Loco);
            }
            else
            {
                CarProtection.Release(Loco);
                ReleaseKept();
                ReleaseKeptPickups();
            }
        }

        // ---- The cars an order goes to ----
        // Persistent Jobs takes the standing cuts at stations far from the player out of the world,
        // and the game's clean-up deletes cars of no job far from the player: an engineer sent to
        // couple to such a cut found nothing there (2026-11-21). The cars on the current order's
        // track are kept (preventDelete, which both leave alone) while the order lasts, and cars
        // Persistent Jobs holds suspended on the tracks still to run are asked back as the train
        // comes near them. Cars elsewhere in the yard don't matter: not kept, they are suspended
        // again and again while the player is far off, and minding them stopped trains on the road
        // each time (#303).

#if !PUBLIC_RELEASE
        /// <summary>How many times an order's cars were brought back from Persistent Jobs (the self-test's).</summary>
        internal int BroughtBack;
#endif

        private Waypoint keptFor;
        private readonly HashSet<TrainCar> kept = new HashSet<TrainCar>();
        private float nextKeep;
        private float nextResume;
        private string bringingBack;
        private float nextAwayLook;
        private bool broughtForOrder;
        private readonly SuspendedCars suspendedCars = new SuspendedCars();
        private readonly HashSet<int> awayTracks = new HashSet<int>();
        private Func<int, bool> isAway;

        /// <summary>The hold while Persistent Jobs brings back an order's yard's cars, or null.</summary>
        private string KeepTheOrdersCars(float now)
        {
            var wp = Engineer.Mode == EngineerMode.Waypoints && Engineer.Queue.Count > 0 ? Engineer.Queue[0] : null;
            if (!ReferenceEquals(wp, keptFor))
            {
                ReleaseKept();
                keptFor = wp;
                nextKeep = 0;
                nextResume = 0;
                nextAwayLook = 0;
                broughtForOrder = false;
            }
            if (wp == null)
                return null;
            var network = world.Network;
            var index = wp.Position.Track;
            if (network == null || index < 0 || index >= network.Tracks.Length || network.Tracks[index] == null)
                return null;
            DV.Logic.Job.Track logic;
            try
            {
                logic = network.Tracks[index].LogicTrack();
            }
            catch (Exception)
            {
                return null;
            }
            var yard = logic?.ID != null && !logic.ID.IsGeneric() ? logic.ID.yardId : null;
            var hold = yard != null ? BringBack(now, wp, yard, network) : null;
            if (hold != null)
                return hold;
            if (logic != null && now >= nextKeep)
            {
                nextKeep = now + 2f;
                KeepCarsOn(logic);
            }
            return null;
        }

        /// <summary>
        /// Asks Persistent Jobs for the yard's suspended cars on the way, once near; the hold, if
        /// the train can go no nearer without them. When they are back it plans again, running or not.
        /// </summary>
        private string BringBack(float now, Waypoint wp, string yard, Network network)
        {
            var stopping = Engineer.StoppingDistance;
            var onTheWay = false;
            if (PersistentJobs.Suspended(yard) && (bringingBack != null || SuspendedCars.InReach(ToTheOrder(wp, network), stopping)))
            {
                if (now >= nextAwayLook)
                {
                    nextAwayLook = now + 1f;
                    if (!PersistentJobs.SuspendedTracks(yard, network, awayTracks))
                        awayTracks.Add(wp.Position.Track);
                }
                var step = suspendedCars.Next(ToAwayCars(wp, network), stopping);
                onTheWay = step != SuspendedCarsStep.RunOn;
                if (onTheWay)
                {
                    bringingBack = yard;
                    if (now >= nextResume)
                    {
                        nextResume = now + 5f;
                        if (PersistentJobs.Resume(yard))
                            Main.Log($"{Name}: asked Persistent Jobs to bring back the cars at {yard} for {wp.Label ?? "its order"}");
                    }
                }
            }
            if (bringingBack == null)
                return null;
            if (onTheWay || PersistentJobs.Busy)
            {
                if (!onTheWay)
                    suspendedCars.Next(ToAwayCars(wp, network), stopping);
                return suspendedCars.Holding ? $"Waiting for Persistent Jobs to bring back the cars at {bringingBack}" : null;
            }
            Main.Log($"{Name}: the cars at {bringingBack} are back; planning again");
#if !PUBLIC_RELEASE
            BroughtBack++;
#endif
            bringingBack = null;
            broughtForOrder = true;
            suspendedCars.Reset();
            awayTracks.Clear();
            nextAwayLook = 0;
            Engineer.Replan();
            nextKeep = 0;
            return null;
        }

        /// <summary>How far the order is, m: along the route, or before there is one, in a straight line.</summary>
        private double ToTheOrder(Waypoint wp, Network network)
        {
            var route = Engineer.Route;
            if (route != null)
                return SuspendedCars.Remaining(route, Engineer.LegIndex, Engineer.Progress);
            return State.OnTrack ? Vector2.Distance(network.MapPointAt(State.EndA), network.MapPointAt(wp.Position)) : 0;
        }

        /// <summary>
        /// How far the train has to run to the suspended cars on its way, m. Before there is a
        /// route, an order near by waits for any in the yard (its goals depend on what stands
        /// there), but once only: after that, for those on its own track.
        /// </summary>
        private double ToAwayCars(Waypoint wp, Network network)
        {
            var route = Engineer.Route;
            if (route != null)
                return SuspendedCars.DistanceTo(route, Engineer.LegIndex, Engineer.Progress, isAway ?? (isAway = awayTracks.Contains));
            return awayTracks.Count > 0 && (!broughtForOrder || awayTracks.Contains(wp.Position.Track)) && SuspendedCars.InReach(ToTheOrder(wp, network), 0)
                ? 0
                : double.PositiveInfinity;
        }

        private void KeepCarsOn(DV.Logic.Job.Track logic)
        {
            var registry = SingletonBehaviour<TrainCarRegistry>.Instance;
            if (registry == null)
                return;
            try
            {
                foreach (var list in new[] { logic.GetCarsFullyOnTrack(), logic.GetCarsPartiallyOnTrack() })
                {
                    if (list == null)
                        continue;
                    foreach (var car in list)
                    {
                        if (car == null || !registry.logicCarToTrainCar.TryGetValue(car, out var trainCar) || trainCar == null)
                            continue;
                        var set = trainCar.trainset?.cars;
                        if (set == null || (Loco != null && trainCar.trainset == Loco.trainset))
                            continue;
                        foreach (var c in set)
                        {
                            if (c == null || !kept.Add(c))
                                continue;
                            CarProtection.Acquire(c);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Main.Warn($"{Name}: couldn't keep the cars on its order's track: {e.GetBaseException().Message}");
            }
        }

        // A pickup names its cut by trainset id, and cars Persistent Jobs brings back are a new
        // trainset: a cut picked up later in the queue, suspended meanwhile, would never be taken.
        private readonly HashSet<TrainCar> keptForPickups = new HashSet<TrainCar>();
        private readonly HashSet<TrainCar> stillForPickups = new HashSet<TrainCar>();
        private float nextKeepPickups;

        /// <summary>Keeps the cars of every pickup in the queue, whatever the engineer waits for now.</summary>
        private void KeepQueuedPickups(float now)
        {
            if (now < nextKeepPickups)
                return;
            nextKeepPickups = now + 2f;
            stillForPickups.Clear();
            if (Engineer.Mode == EngineerMode.Waypoints)
            {
                for (var i = 0; i < Engineer.Queue.Count; i++)
                {
                    var owner = Engineer.Queue[i].PickupOwner;
                    if (!owner.HasValue || (Loco.trainset != null && Loco.trainset.id == owner.Value))
                        continue;
                    foreach (var set in Trainset.allSets)
                    {
                        if (set == null || set.id != owner.Value)
                            continue;
                        foreach (var car in set.cars)
                            if (car != null)
                                stillForPickups.Add(car);
                        break;
                    }
                }
            }
            foreach (var car in stillForPickups)
                if (keptForPickups.Add(car))
                    CarProtection.Acquire(car);
            if (keptForPickups.Count == stillForPickups.Count)
                return;
            foreach (var car in keptForPickups)
                if (!stillForPickups.Contains(car))
                    CarProtection.Release(car);
            keptForPickups.IntersectWith(stillForPickups);
        }

        private void ReleaseKeptPickups()
        {
            foreach (var car in keptForPickups)
                CarProtection.Release(car);
            keptForPickups.Clear();
            nextKeepPickups = 0;
        }

        /// <summary>The cars kept for an order go back to as they were.</summary>
        private void ReleaseKept()
        {
            foreach (var car in kept)
                CarProtection.Release(car);
            kept.Clear();
            bringingBack = null;
            suspendedCars.Reset();
            awayTracks.Clear();
        }

        public void Tick(float now)
        {
            var dt = Mathf.Clamp(now - lastTick, 0f, 1f);
            lastTick = now;
            if (Loco == null)
                return;
            if (Engineer.Mode == EngineerMode.Off)
            {
                CancelWhistle();
                whistleDirector.Reset();
                Keep(false);
                pickupAir = null;
                prepared = false;
                return;
            }
            if (Unsupported != null)
            {
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name} {Unsupported}.");
                return;
            }
            if (!MultiplayerGate.MayDriveLoco(Loco))
            {
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name}: {MultiplayerGate.Refusal}.");
                return;
            }
            if (!Controls.Usable)
            {
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name}'s controls can't be worked from here.");
                return;
            }
            if (Engineer.Mode == EngineerMode.Helper && !CheckHelperCouplingAndMu())
                return;
            var settled = Controls.WatchCab(now);
            if (settled != null)
                Main.Log($"{Name}: its cab settled the {settled} (not your hand)");
            var moved = Controls.MovedByAnother(now);
            if (moved != null)
            {
                // Riding back in the train, the player didn't ease the throttle: that is protection gear.
                if (PlayerAtControls() && (PlayerByLevers() || !Controls.OnlyThrottleEased(now)))
                {
                    Main.Log($"{Name}: handed back: the {moved} moved, {Controls.Movement(moved)}");
                    Stop(secure: false);
                    Main.Notify($"AI engineer: you moved {Name}'s {moved}, so its controls are yours.");
                    return;
                }
                if (Controls.OnlyThrottleEased(now))
                {
                    // Wheel-slip or overheat protection easing the throttle: the engineer follows it.
                    Controls.FollowEasedThrottle(now);
                    if (!easedNoted)
                        Main.Log($"{Name}: something eased its throttle (wheel-slip or overheat protection?); the engineer follows it");
                    easedNoted = true;
                }
                else
                {
                    // No one aboard and a lever moved: another mod, another player, a linked loco.
                    // Not a train to leave running with nobody driving.
                    Stop(secure: true);
                    Main.Notify($"AI engineer: something else moved {Name}'s {moved}; the engineer has stopped the train and let go.");
                    return;
                }
            }
            if (Rescuing && !CheckRescue())
                return;
            Keep(true);
            KeepQueuedPickups(now);
            // Road and Yard moves keep their way relative to the loco, whichever end is A.
            if (Engineer.Mode == EngineerMode.Road || Engineer.Mode == EngineerMode.Yard)
                Engineer.SetToward(MoveForward ? FrontEnd : FrontEnd.Other());

            var state = Read();
            State = state;
            HasState = true;
            standing = Math.Abs(state.SpeedTowardA) < Engineer.StandingSpeed;
            if (pickupAir is { } pickup)
            {
                if (Engineer.Mode != EngineerMode.Waypoints || Engineer.Queue.Count == 0
                    || Engineer.Queue[0] != pickup.Order || pickup.Joint == null || pickup.Mate == null
                    || pickup.Joint.coupledTo != pickup.Mate)
                    pickupAir = null;
                else if (standing)
                {
                    pickupAir = null;
                    ConnectPickupAir(pickup.Joint, pickup.Count);
                }
            }
            // On hold, or parked until the player releases it, a loco needs no engine: a dead one
            // isn't started, and one that won't start doesn't lose its orders for it.
            var parked = standing && Engineer.AwaitsRelease;
            var resting = Paused || parked;
            if (state.CanMove || resting || state.Supply != LinePower.Unknown)
            {
                if (!float.IsNegativeInfinity(crankingUntil))
                    ReleaseStarter();
                startAttempts = 0;
            }
            else if (Main.Settings.AutoStart)
            {
                if (now < crankingUntil)
                {
                    // Keep holding the starter continuously across cold-start crank windows (e.g. Dynamic Seasons winter).
                    Loco.SimController?.controlsOverrider?.Starter?.Set(1f);
                }
                else
                {
                    if (!float.IsNegativeInfinity(crankingUntil))
                        ReleaseStarter();
                    if (now - lastStartAttempt > StartRetrySeconds)
                    {
                        if (startAttempts >= StartTries)
                        {
                            Stop(secure: true);
                            Main.Notify($"AI engineer: {Name} won't start (out of fuel, or a fuse?); the engineer has let go.");
                            return;
                        }
                        lastStartAttempt = now;
                        startAttempts++;
                        BeginStart(now);
                    }
                }
            }

            if (Engineer.Mode == EngineerMode.Helper)
            {
                CancelWhistle();
                whistleDirector.Reset();
                TickHelper(now, dt, state);
                return;
            }

            if (Depot != null)
                ReviewDepot(now);

            // While a job run's next moves are planned on another thread the train stands: an
            // order waiting behind the run mustn't set off in between. Read afresh each tick, so
            // a run that ends or is canceled can't leave the engineer held.
            string missingCars = null;
            // Parked until the player releases it, it needs no power: its wait is what shows, with its Release.
            Engineer.Holding = WatchTheFuse(state) && !parked
                ? TractionMotors.FuseStatus
                : !parked && Gearbox != null && Gearbox.Faulted ? "Gearbox shift didn't confirm: holding power off"
                : Jobs != null && Jobs.Planning ? "Planning the jobs' next moves"
                : Sort != null && Sort.HoldingReason != null ? Sort.HoldingReason
                : parkedCold && !resting && state.CanMove && LowOnAir ? Steam?.Waiting(standing) ?? (airStuck ? NoAirStatus : "Building air before letting the hand brake off")
                : DeferredHead ? "Waiting for the current run to finish"
                : (missingCars = KeepTheOrdersCars(now)) ?? (parked ? null : Steam?.Waiting(standing));
            Engineer.HoldReason = missingCars != null ? EngineerReason.MissingCars : EngineerReason.ExternalHold;
            if (Steam != null && !steamNoted)
            {
                steamNoted = true;
                var note = Steam.PlayerFires ? "you're firing: the engineer leaves the fire and the water to you" : Steam.Note;
                if (note != null)
                    Tell(note);
                Main.Log($"{Name}: steam, {(Steam.PlayerFires ? "fired by the player" : Steam.Realistic ? "fired by Realistic Firing's fireman" : "fired by the engineer")}, {Steam.Pressure:F1} bar");
            }
            var before = Engineer.Route;
            var previousHead = Engineer.Queue.Count > 0 ? Engineer.Queue[0] : null;
            var previousAssignment = assignment;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var output = Engineer.Tick(dt, state, world);
            var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            SlowestTickMs = Math.Max(SlowestTickMs, ms);
            ObserveHistory(now, previousHead);
            if (previousHead != null && (previousHead.Outcome == OrderOutcome.NoCars || previousHead.Outcome == OrderOutcome.NotCoupled)
                && (Engineer.Queue.Count == 0 || Engineer.Queue[0] != previousHead))
                Fleet.ReportIncident(now, $"Coupling missed at {previousHead.Label ?? "waypoint"}");
            Fleet.Observe(now, Engineer.Reason, Engineer.Status, Paused, Jobs?.RequiresOperator == true,
                standing, Engineer.Mode == EngineerMode.Waypoints && Engineer.Queue.Count == 0 && Jobs == null && Sort == null);
            if (ms > SlowTickMs)
                Main.Warn($"{Name}: engineer tick took {ms:F1} ms ({(Engineer.Route != before ? "planned a route" : Engineer.Status)})");
#if !PUBLIC_RELEASE
            var logRoute = Main.Settings.LogRoutes || Diagnostics.SelfTest.Requested;
#else
            var logRoute = Main.Settings.LogRoutes;
#endif
            if (logRoute && Engineer.Route != null && !ReferenceEquals(Engineer.Route, before))
                Main.Log($"{Name}: route {Engineer.Route.Length:F0} m, {Engineer.Route.Reversals} reversals, planned in {ms:F1} ms\n{Describe(Engineer.Route)}");
            if (Engineer.Route != null && !ReferenceEquals(Engineer.Route, before))
            {
                try
                {
                    LogFirstRoute(state);
                }
                catch (Exception e)
                {
                    // A log line must never stop a train.
                    Main.Warn($"{Name}: couldn't log its route: {e.GetType().Name}: {e.Message}");
                }
            }
            LogWaits(state);
            if (Engineer.TakeGiveUp(out var cause, out var grade, out var underWay))
            {
#if !PUBLIC_RELEASE
                // Record the decision tick. Periodic grade samples can miss
                // a grip spike or rollback between notches.
                var pullKn = state.GripForce * Math.Max(state.GripShare, state.UnsandedGripShare) / 1000;
                var holdKn = state.TrainMass * 9.81 * (Math.Max(0, grade) + Engineer.Tuning.StartRolling) / 1000;
                Main.Log($"{Name} gave up ({cause}) at {state.SpeedTowardA:F3} m/s toward A, grade {grade:P2}, hand brakes {state.HandbrakesOn}, pull {pullKn:F1} kN, need {holdKn:F1} kN, unsanded limit {state.GripForce / 1000:F1} kN, grip {state.GripShare:P1}, slip {state.Slipping}, current {state.MotorAmpsShare:P1}, sand {Controls.Sanding}");
#endif
                CantMoveIt(cause, grade, underWay);
            }
            if (Engineer.Note != null)
            {
                Tell(Engineer.Note);
                Engineer.Note = null;
            }
            if (Engineer.LogNote != null)
            {
                LastLogged = Engineer.LogNote;
                Main.Log($"{Name}: {Engineer.LogNote}");
                Engineer.LogNote = null;
            }
            WatchForTrouble(state, now);
            WatchForStanding(now);
            if (Rescuing && !CheckRescueMove())
                return;
            if (!output.Active)
            {
                CancelWhistle();
                whistleDirector.Reset();
                return;
            }
            if (standing && (state.Supply.Interrupted() || (resting && (!Controls.EngineRunning || LowOnAir))))
            {
                // No engine (or, on steam, no fire), so no compressor: what air it has may be little, or leak away while it waits.
                // The train brake still has to work the cars behind it.
                if (!parkedCold)
                    Controls.CutIn();
                Controls.ApplyHandbrake();
                parkedCold = true;
                prepared = false;
                airRoseAt = float.NaN;
            }
            else if (parkedCold && !resting && state.CanMove && LowOnAir)
            {
                if (Steam != null)
                    Controls.StartAirPump();
                WatchAirRise(now);
            }
            else if (!prepared && !(parkedCold && (resting || !state.CanMove || LowOnAir)))
            {
                parkedCold = false;
                airStuck = false;
                // Once as it takes over: cut in the brake valve, take off the loco's hand brake.
                Controls.Prepare();
                if (Gearbox != null)
                    Main.Log($"{Name}: manual gearbox: {Gearbox.Summary()}");
                prepared = true;
            }
            bool? forward = null;
            if (output.Toward.HasValue)
                forward = output.Toward.Value == FrontEnd;
            Controls.Apply(output.Controls, forward, Math.Abs(state.SpeedTowardA) < Engineer.StandingSpeed, now, state.SpeedTowardA, state.Slipping);
            if (output.Controls.FinishGradeStop && state.OnTrack && !state.WheelSliding)
                FinishGradeStop(output.Controls, dt);
#if !PUBLIC_RELEASE
            if (output.Controls.Throttle > 0 && output.Controls.LocoBrake >= 1 && !state.PowerCut)
                TookUpPowerForTest = true;
            if (output.Controls.Sand && dt > 0f)
                SandSecondsForTest += dt;
#endif
            TickDrivingWhistle(now, in state, in output);
            if (Steam != null)
            {
                var stopAhead = Engineer.Route != null ? Math.Max(0, Engineer.StopAt - Engineer.Progress) : double.PositiveInfinity;
                var road = Engineer.Mode == EngineerMode.Road || (Engineer.Route != null && Engineer.Route.Length > 2000);
                TickSteam(now, (float)output.Controls.Throttle, state.SpeedTowardA, stopAhead, road);
            }

            // Retain the current assignment while the engineer brakes. No new
            // job or sort step may be planned from stale car positions.
            if (Paused || world.Occupancy.ScanIncomplete)
                return;
            if (output.SetHandbrakes > 0)
                SetHandbrakes(output.SetHandbrakes);
            if (output.ReleaseHandbrakes)
                ReleaseHandbrakes();
            // With its train brake off, any loco on the train it doesn't work (not MU-linked) gives up its
            // independent brake: that loco's cylinders count in the release wait, so this must come first.
            if (output.ReleaseHandbrakes || output.Controls.TrainBrake < 0.05)
                ReleaseIdleLocoBrakes();
            if (output.CoupleAt.HasValue)
                Couple(output.CoupleAt.Value, output.CoupleOwner);
            if (output.Cut.HasValue)
                Cut(output.Cut.Value);
            if (Jobs != null)
            {
                // Timed and logged as the engineer's own is. The plan of a step, the dearest thing the
                // mod does, is worked out on another thread (JobRun.PlanStep); what is left here is
                // reading the jobs and cars, and queuing the orders.
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                Jobs.Tick(this);
                ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                SlowestJobsTickMs = Math.Max(SlowestJobsTickMs, ms);
                if (ms > SlowTickMs)
                    Main.Warn($"{Name}: working jobs took {ms:F1} ms this tick ({Jobs?.Status})");
            }
            if (Sort != null)
            {
                started = System.Diagnostics.Stopwatch.GetTimestamp();
                Sort.Tick(this);
                ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                SlowestJobsTickMs = Math.Max(SlowestJobsTickMs, ms);
                if (ms > SlowTickMs)
                    Main.Warn($"{Name}: sorting yard took {ms:F1} ms this tick ({Sort?.Status})");
            }
            if (Main.Settings.AutoShutdown && assignment == null && Engineer.Queue.Count == 0 &&
                (previousAssignment == null ? previousHead?.Outcome == OrderOutcome.Done :
                    previousAssignment is JobRun completed && completed.FinishedAll))
                ParkAfterWork();
        }

        private void ParkAfterWork()
        {
            // Leave the compressor running on a consist. A solo engine must
            // be secured independently of air before the shutdown pulse.
            if (Engineer.Mode != EngineerMode.Waypoints || Steam != null || Rescuing || Depot != null ||
                Loco.trainset?.cars.Count != 1 || PlayerByLevers() || !IndependentLocomotive() ||
                !standing || Math.Abs(Loco.GetForwardSpeed()) > 0.05f || !Controls.EngineRunning)
                return;
            var brakes = Loco.brakeSystem;
            var off = Loco.SimController?.controlsOverrider?.PowerOff;
            if (brakes == null || !brakes.hasHandbrake || off == null)
                return;
            Controls.ApplyHandbrake();
            if (!(brakes.handbrakePosition >= 0.95f))
                return;
            Stop(secure: true);
            off.Set(1f);
            RecordEvent("Parked on hand brake and requested engine shutdown");
        }

        private const string NoAirStatus = "No air building: check the compressor. Parked on its hand brake";
        private const float AirRiseSeconds = 60f;
        private float airRoseAt = float.NaN;
        private float airBest;
        private bool airStuck;

        /// <summary>Told once if the main reservoir stops filling: a damaged compressor, say. It stays parked.</summary>
        private void WatchAirRise(float now)
        {
            var air = Loco.brakeSystem.mainReservoirPressure;
            if (float.IsNaN(airRoseAt) || air > airBest + 0.1f)
            {
                airBest = air;
                airRoseAt = now;
                airStuck = false;
            }
            else if (!airStuck && now - airRoseAt > AirRiseSeconds)
            {
                airStuck = true;
                Tell("the main reservoir isn't filling, so I'm staying on the hand brake. Check the compressor, or haul the loco to a service track");
            }
        }

        /// <summary>
        /// Starts a shut-down loco. Uses stock <see cref="StartupHelper.Startup"/> for steam,
        /// and flips fuses + holds the starter continuously for up to <see cref="ColdStartCrankSeconds"/>
        /// on diesels/electrics so cold-weather mods (e.g. Dynamic Seasons winter) finish cranking
        /// instead of being cut off at stock StartupHelper's 6 s timeout.
        /// </summary>
        private void BeginStart(float now)
        {
            if (Loco == null)
                return;
            // A helper's brake valve stays out: the pipe is the lead's to work. How it stood is noted before the start moves it.
            if (Helper != null)
                Controls.CutOutForHelping();
            if (CarTypes.IsSteamLocomotive(Loco.carLivery))
            {
                StockStart();
                return;
            }
            var sim = Loco.SimController;
            var flow = sim?.SimulationFlow;
            var ov = sim?.controlsOverrider;
            if (sim == null || flow == null || ov == null)
            {
                StockStart();
                return;
            }
            if (Helper == null)
                ov.BrakeCutout?.Set(1f);
            // Parked cold, it keeps its hand brake until it runs and has air.
            if (!parkedCold)
                ov.Handbrake?.Set(0f);
            ov.IndependentBrake?.Set(1f);
            if (Loco.brakeSystem != null && Loco.brakeSystem.hasCompressor)
                Loco.brakeSystem.SetMainReservoirPressure(9f);
            for (var i = 0; i < flow.AllFuses.Count; i++)
                flow.AllFuses[i].ChangeState(true);
            if (ov.Starter != null)
            {
                ov.Starter.Set(1f);
                crankingUntil = now + ColdStartCrankSeconds;
            }
        }

        // The game's own start takes the hand brake off and cuts the brake valve in, whoever's they are.
        private void StockStart()
        {
            StartupHelper.Startup(Loco);
            if (Helper != null)
                Controls.CutOutForHelping();
            if (parkedCold)
                Controls.ApplyHandbrake();
        }

        private void ReleaseStarter()
        {
            crankingUntil = float.NegativeInfinity;
            try
            {
                Loco?.SimController?.controlsOverrider?.Starter?.Set(0f);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The slowest tick of a job or sort run since the game started, ms.</summary>
        public static double SlowestJobsTickMs { get; private set; }

        private string lastStatus;
        private float waitingSince;

        /// <summary>
        /// Logs each wait as it begins and how long the last one took: a
        /// stop for a switch, for cars, for the brakes, or for want of a
        /// route, the things a player sees as the train standing.
        /// </summary>
        private void LogWaits(TrainState state)
        {
            var status = Engineer.Status;
            if (status == lastStatus)
                return;
            var wasWaiting = IsWait(lastStatus);
            var waiting = IsWait(status);
            // A wait's figures change as it goes ("2.1 of 4.2 bar"): the same wait.
            if (wasWaiting && waiting && Stem(status) == Stem(lastStatus))
            {
                lastStatus = status;
                return;
            }
            if (wasWaiting)
                Main.Log($"{Name}: waited {Time.time - waitingSince:F0} s: {lastStatus}");
            if (waiting)
            {
                waitingSince = Time.time;
                Main.Log($"{Name}: {status} ({Math.Abs(state.SpeedTowardA) * 3.6:F1} km/h, {state.CarCount} cars, air {(state.Controls.SlowAir ? Engineer.IndependentOnly(state) ? "slow, on the independent" : "slow" : "stock")}; leg {Engineer.LegIndex + 1}, {Engineer.StopAt - Engineer.Progress:F1} m to its stop)");
            }
            lastStatus = status;
        }

        private static bool IsWait(string status) =>
            status != null && (status.StartsWith("Waiting:") || status.StartsWith("Stopping:") || status.StartsWith("Releasing")
                               || status.StartsWith("Charging") || status.StartsWith("Taking off") || status.StartsWith("No route")
                               || status.StartsWith("Off the route") || status.StartsWith("Couldn't") || status.StartsWith("Can't") || status.StartsWith("The waypoint"));

        private static string Stem(string status)
        {
            var colon = status.IndexOf(':');
            return colon > 0 ? status.Substring(0, colon) : status;
        }

        /// <summary>Evaluates rulebook whistle/horn triggers at the engineer's tick rate (zero allocation).</summary>
        private void TickDrivingWhistle(float now, in TrainState state, in EngineerOutput output)
        {
            if (!Controls.HasHorn || (Main.Settings != null && !Main.Settings.WhistleSignals))
            {
                if (whistlePlayer.Active || hornCommanded)
                    CancelWhistle();
                whistleDirector.Reset();
                return;
            }

            var leg = Engineer.ActiveLeg;
            var progress = Engineer.Progress;
            var toStop = leg != null ? Math.Max(0.0, Engineer.StopAt - progress) : 0.0;
            var absSpeed = Math.Abs(state.SpeedTowardA);

            var starting = !Engineer.HoldingForStart && output.Toward.HasValue && Engineer.TargetSpeed > 0.2
                && (output.Controls.Throttle > 0.01
                    || (output.Controls.LocoBrake < 0.05 && output.Controls.TrainBrake < 0.05 && !state.PowerCut));

            var braking = output.Controls.Throttle <= 0.01
                && (output.Controls.LocoBrake > 0.05 || output.Controls.TrainBrake > 0.05);
            var stopping = (braking && (Engineer.TargetSpeed <= 0.8 || toStop <= 35.0
                    || (Engineer.Mode == EngineerMode.Waypoints && Engineer.Queue.Count == 0)
                    || !output.Toward.HasValue))
                || (output.Controls.Throttle <= 0.01 && Engineer.TargetSpeed <= 0.1 && toStop <= 10.0);

            var net = world.Network;
            var trackStations = net?.TrackStations;
            var curStation = StationOf(trackStations, state.EndA.Track) ?? StationOf(trackStations, state.EndB.Track);

            var ctx = new WhistleContext
            {
                Now = now,
                Speed = state.SpeedTowardA,
                TargetSpeed = Engineer.TargetSpeed,
                ToStop = toStop,
                Active = true,
                MovingForward = output.Toward.HasValue ? output.Toward.Value == state.LocoFront : (Controls.ReverserForward ?? true),
                Starting = starting,
                Stopping = stopping,
                OnYardTrack = curStation != null,
                CurrentStation = curStation,
            };

            if (leg != null && absSpeed >= 1.0)
            {
                if (net?.Crossings != null && net.Crossings.TryFindNextCrossing(leg, progress, 250.0, out var cId, out var cDist))
                {
                    ctx.HasCrossingAhead = true;
                    ctx.CrossingId = cId;
                    ctx.CrossingDistance = cDist;
                }
                if (curStation == null && trackStations != null && CrossingIndex.TryFindNextStation(leg, progress, 360.0, trackStations, out var stAhead, out var stDist))
                {
                    ctx.HasStationAhead = true;
                    ctx.StationAhead = stAhead;
                    ctx.StationDistance = stDist;
                }
            }

            var signal = whistleDirector.Update(in ctx);
            if (!signal.HasValue)
                return;

            var timing = Main.Settings != null ? Main.Settings.Whistle : WhistleTiming.Default;
            if (!whistlePlayer.Play(signal.Value, now, timing))
                return;

#if !PUBLIC_RELEASE
            WhistleHistoryForTest.Add((now, signal.Value));
#endif
            if (Main.Settings == null || Main.Settings.LogWhistle)
            {
                var detail = signal.Value == DrivingSignal.Crossing ? $" ({ctx.CrossingDistance:F0} m)"
                    : signal.Value == DrivingSignal.Station ? $" ({ctx.StationAhead}, {ctx.StationDistance:F0} m)"
                    : "";
                Main.Log($"{Name}: whistle {WhistlePlayer.Describe(signal.Value)}{detail}");
            }
            TickWhistle(now);
        }

        private static string StationOf(string[] trackStations, int track) =>
            trackStations != null && track >= 0 && track < trackStations.Length ? trackStations[track] : null;

        /// <summary>Verifies a helper is still coupled to its lead and hasn't joined MU with the lead or another helper; stands down cleanly if not.</summary>
        private bool CheckHelperCouplingAndMu()
        {
            if (Helper == null || Helper.Lead == null || Helper.Lead.trainset != Loco.trainset)
            {
                var lead = Helper?.Lead != null ? Helper.Lead.ID : "the lead";
                Stop(secure: true);
                Main.Notify($"AI engineer: {Name} is no longer coupled to {lead}: it has stopped helping, brakes on.");
                return false;
            }
            if (MultipleUnitLink.AreLinked(Loco, Helper.Lead))
            {
                var lead = Helper.Lead.ID;
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name} is now linked in MU with {lead}: it has stopped helping (MU has its controls).");
                return false;
            }
            var tx = MultipleUnitLink.WirelessTransmitterOf(Loco);
            if (tx != null && tx != Loco)
            {
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name} is now controlled wirelessly by {tx.ID}: it has stopped helping.");
                return false;
            }
            var otherHelper = Host.MuHelperFor(Loco);
            if (otherHelper != null && otherHelper != Loco)
            {
                Stop(secure: false);
                Main.Notify($"AI engineer: {Name} is now linked in MU with helper {otherHelper.ID}: {otherHelper.ID} will work both.");
                return false;
            }
            return true;
        }

        /// <summary>A helper's tick: its levers from the lead's and its own (or its MU group's) protection sensors; its fire seen to on steam.</summary>
        private void TickHelper(float now, float dt, TrainState state)
        {
            if (!CheckHelperCouplingAndMu())
                return;

            MultipleUnitLink.CollectGroup(Loco, helperMuGroup);

            // Auto-start any shut-down partner locomotives in the helper's MU group.
            if (Main.Settings.AutoStart && helperMuGroup.Count > 1 && now - lastMuStartAttempt > StartRetrySeconds)
            {
                var startedAny = false;
                for (var i = 0; i < helperMuGroup.Count; i++)
                {
                    var partner = helperMuGroup[i];
                    if (partner == null || partner == Loco)
                        continue;
                    var reader = partner.SimController?.controlsOverrider?.EngineOnReader;
                    if (reader != null && !reader.IsOn && LinePowerReader.Read(partner) == LinePower.Unknown)
                    {
                        Controls.CutOutForHelping(partner);
                        StartupHelper.Startup(partner);
                        Controls.CutOutForHelping(partner);
                        startedAny = true;
                    }
                }
                if (startedAny)
                    lastMuStartAttempt = now;
            }

            // Watch telemetry strictly on the helper and its own MU group (never the lead).
            var fuseOff = WatchTheFuse(state);
            double worstHeat = Motors != null ? Motors.Temperature : (Gearbox?.ThermalHeat ?? Thermal?.Temperature ?? 0);
            double worstAmps = Motors?.AmpsShare ?? 0;
            var slipping = false;
            double slipLevel = 0;
            double gripShare = 0;
            double unsandedGripShare = 0;
            double? sandLevel = null;

            for (var i = 0; i < helperMuGroup.Count; i++)
            {
                var car = helperMuGroup[i];
                if (car == null)
                    continue;
                if (car != Loco)
                {
                    var partnerSession = Host.SessionFor(car, false);
                    TractionMotors pMotors;
                    DrivetrainThermal pThermal;
                    if (partnerSession != null)
                    {
                        pMotors = partnerSession.Motors;
                        pThermal = partnerSession.Thermal;
                    }
                    else
                    {
                        if (!partnerSensors.TryGetValue(car, out var cached))
                        {
                            var pm = TractionMotors.For(car);
                            var pt = pm == null ? DrivetrainThermal.For(car) : null;
                            cached = (pm, pt);
                            partnerSensors[car] = cached;
                        }
                        pMotors = cached.Motors;
                        pThermal = cached.Thermal;
                    }
                    if (pMotors != null)
                    {
                        if (pMotors.Temperature > worstHeat)
                            worstHeat = pMotors.Temperature;
                        if (pMotors.AmpsShare > worstAmps)
                            worstAmps = pMotors.AmpsShare;
                        var pReader = car.SimController?.controlsOverrider?.EngineOnReader;
                        if ((pReader == null || pReader.IsOn) && pMotors.FuseOff)
                            fuseOff = true;
                    }
                    else if (pThermal != null && pThermal.Temperature > worstHeat)
                    {
                        worstHeat = pThermal.Temperature;
                    }
                }
                var slip = car.SimController != null ? car.SimController.wheelslipController : null;
                if (slip != null)
                {
                    if (slip.IsWheelslipping)
                    {
                        slipping = true;
                        if (slip.wheelslip > slipLevel)
                            slipLevel = slip.wheelslip;
                    }
                    if (slip.DrivingForce != null && !slip.IsEngineBraking)
                    {
                        var force = Math.Abs(slip.DrivingForce.generatedForce);
                        var limit = GripLimit(car, slip);
                        if (limit > 1f)
                        {
                            var share = force / limit;
                            var sandCoef = Math.Max(1f, slip.SandCoef);
                            if (share > gripShare)
                                gripShare = share;
                            var unsanded = share * sandCoef;
                            if (unsanded > unsandedGripShare)
                                unsandedGripShare = unsanded;
                        }
                    }
                }
                var sandBox = car.SimController != null && car.SimController.resourceContainerController != null
                    ? car.SimController.resourceContainerController.GetResourceContainer(LocoSim.Resources.ResourceContainerType.SAND)
                    : null;
                if (sandBox != null)
                {
                    var fill = (double)sandBox.normalizedReadOutPort.Value;
                    if (!sandLevel.HasValue || fill < sandLevel.Value)
                        sandLevel = fill;
                }
            }

            var telemetry = new HelperTelemetry
            {
                EngineRunning = state.CanMove && !state.Supply.Interrupted(),
                FuseOff = fuseOff,
                GearboxFaulted = Gearbox != null && Gearbox.Faulted,
                PowerCut = state.PowerCut,
                DrivetrainMaxSpeed = state.DrivetrainMaxSpeed,
                MotorHeat = worstHeat,
                AmpsShare = worstAmps,
                Slipping = slipping,
                SlipLevel = slipLevel,
                GripShare = gripShare,
                UnsandedGripShare = unsandedGripShare,
                RailAdhesion = state.RailAdhesion,
                SandLevel = sandLevel,
            };

            var regulator = Helper.Tick(now, dt, standing, Loco.GetForwardSpeed(), telemetry, helperMuGroup);
            if (Steam != null)
                TickSteam(now, regulator, state.SpeedTowardA, double.PositiveInfinity, road: true);
        }

        /// <summary>The fire and the water seen to, and a firing player told what they need to know.</summary>
        private void TickSteam(float now, float regulator, double speed, double stopAhead, bool road)
        {
            try
            {
                Steam.Tick(now, regulator, standing, speed, stopAhead, road);
                var warning = Steam.NextWarning(now);
                if (warning != null)
                    Tell(warning);
            }
            catch (Exception e)
            {
                Main.Warn($"{Name}: its fire couldn't be seen to: {e.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// The engineer gave up on moving its train: the player is told
        /// which loco, that it can't start or keep the train moving here,
        /// and why as far as it knows; a job run ends with it.
        /// </summary>
        private void CantMoveIt(CantMove cause, double grade, bool underWay)
        {
            CancelAssignment("it couldn't move the train");
            var tonnes = 0f;
            var set = Loco.trainset;
            if (set != null)
                foreach (var car in set.cars)
                    if (car != null && car.massController != null)
                        tonnes += car.massController.TotalMass / 1000f;
            var on = grade >= 0.003 ? $"a {grade * 100:F1} % grade" : "the level";
            if (cause == CantMove.InsufficientBrakes)
            {
                Tell($"full service cannot hold {tonnes:F0} t on {on} once moving. Keeping the hand brakes set. Reduce the load or add braking power before trying again");
                return;
            }
            if (cause == CantMove.HoldCharge)
            {
                Tell($"can't hold {tonnes:F0} t on {on} while its reservoirs charge (crept {Engineer.Settings.MaxAirWaitCreep:F0} m with every hand brake set). It's holding the train on its brakes; give it another order to try again, perhaps with fewer cars");
                return;
            }
            var wet = Weather.Wetness() > 0.3f;
            // Not slipping and no grade to speak of: no loco is beaten by its train on the level,
            // so something holds it (a DE2 and 198 t under Realistic Brakes, 2026-11-19).
            if (cause == CantMove.Power && grade < 0.005)
                cause = CantMove.Unknown;
            var why = cause == CantMove.RailWontHold ? $"the{(wet ? " wet" : "")} rail won't hold {tonnes:F0} t on {on}: starting, the wheels would only slip and the train roll back"
                : cause == CantMove.Grip ? $"the wheels slip{(wet ? " on the wet rail" : "")} with {tonnes:F0} t on {on}"
                : cause == CantMove.Power ? $"{tonnes:F0} t is too heavy for it on {on}"
                : "it won't move under power, so something is holding it: a hand brake on, or a brake that won't come off?";
            var help = cause == CantMove.Unknown ? "" : ", perhaps with fewer cars";
            Tell($"can't {(underWay ? "keep the train moving" : "get the train moving")} here: {why}. It's holding the train on its brakes; give it another order to try again{help}");
        }

        private void Tell(string note)
        {
            LastNote = note;
            RecordEvent(note);
            Main.Notify($"AI engineer: {Name}: {note}.");
            Main.Log($"{Name}: {note}");
        }

        /// <summary>Whether the traction motors' fuse is off with the engine running: the player is told once each time.</summary>
        private bool WatchTheFuse(TrainState state)
        {
            var off = Motors != null && state.CanMove && Motors.FuseOff;
            if (off && !fuseTold)
                Tell(Motors.FuseNote);
            fuseTold = off;
            return off;
        }

        private Waypoint routeLoggedFor;

        private void LogFirstRoute(TrainState state)
        {
            var head = Engineer.Queue.Count > 0 ? Engineer.Queue[0] : null;
            var route = Engineer.Route;
            if (head == null || ReferenceEquals(head, routeLoggedFor) || route.Legs.Count == 0)
                return;
            routeLoggedFor = head;
            var leg = route.Legs[0];
            var way = leg.Leader == state.LocoFront ? "loco's front first" : "loco's rear first";
            var net = world.Network;
            Main.Log($"{Name}: to {head.Label}: standing on {net.Describe(state.EndA.Track)} / {net.Describe(state.EndB.Track)}, {state.CarCount} cars, " +
                $"reverser {(state.Reverser.HasValue ? (state.Reverser == state.LocoFront ? "forward" : "reverse") : "neutral")}; " +
                $"route {route.Length:F0} m, {route.Reversals} reversals, sets off {way}, {leg.Length:F0} m\n{Describe(route)}");
        }

        /// <summary>A route, leg by leg, for the log: its pieces (track IDs and offsets) and switches.</summary>
        private string Describe(Route route)
        {
            var b = new System.Text.StringBuilder();
            for (var l = 0; l < route.Legs.Count; l++)
            {
                var leg = route.Legs[l];
                b.Append($"  leg {l + 1}, {leg.Leader} leading, {leg.Length:F0} m:");
                foreach (var p in leg.Pieces)
                    b.Append($" [{p.Track} {world.Network.Describe(p.Track)} {p.From:F0}->{p.To:F0}]");
                foreach (var sw in leg.Switches)
                    b.Append($" sw{sw.Junction}={sw.Branch}@{sw.AtDistance:F0}");
                b.Append('\n');
            }
            return b.ToString().TrimEnd();
        }

        /// <summary>Seconds a train may stand on one order before the player is told what it waits on.</summary>
        private const float StandingNotice = 300f;

        private Waypoint stoodOn;
        private float stoodSince;
        private bool stoodTold;
        private Waypoint impossibleTold;
        private float noTractionSince = float.NaN;
        private Waypoint powerWarning;

        /// <summary>
        /// Tells the player, once an order, when the train has stood five
        /// minutes on it and what the engineer says it is waiting on: cars
        /// ahead, a switch, a route, the brakes. A train that stands and
        /// says nothing looks broken.
        /// </summary>
        private void WatchForStanding(float now)
        {
            var head = Engineer.Mode == EngineerMode.Waypoints && Engineer.Queue.Count > 0 ? Engineer.Queue[0] : null;
            var status = Engineer.Status ?? "";
            // No voltage reader is guaranteed on custom electrics. Report what
            // the controls and motion show without diagnosing a missing wire.
            var trying = !Paused && standing && head != null && !DeferredHead &&
                head.WaitCondition == null && !Engineer.AwaitsRelease && Steam == null;
            var noPower = trying && Engineer.Reason == EngineerReason.NoPower;
            var electric = noPower && State.Supply != LinePower.Unknown;
            var off = noPower && !Main.Settings.AutoStart;
            if (!trying || head != stoodOn || Controls.Throttle < 0.1f || Engineer.TargetSpeed <= 0 ||
                State.Slipping || State.GripShare > 0.01 || State.MotorAmpsShare > 0.01)
                noTractionSince = float.NaN;
            else if (float.IsNaN(noTractionSince))
                noTractionSince = now;
            if (head != null && powerWarning != head && (electric || off || now - noTractionSince >= 25f))
            {
                powerWarning = head;
                Tell(electric ? State.Supply.Notice()
                    : off ? "the engine is off and automatic starting is disabled. Start it to continue"
                    : "the throttle is open but the train hasn't moved. Check power, brakes and the pantograph if fitted");
            }
            if (!Paused && head != null && Engineer.Reason == EngineerReason.WaitImpossible)
            {
                if (!ReferenceEquals(head, impossibleTold))
                    Main.Notify($"AI engineer: {Name} is waiting {head.WaitCondition?.Message}, which can't happen now. {status}");
                impossibleTold = head;
                stoodOn = null;
                return;
            }
            // A wait the order itself asks for ("At X; waiting 240 s") isn't trouble.
            if (Paused || head == null || !standing || DeferredHead || Engineer.Reason == EngineerReason.ScheduledWait)
            {
                stoodOn = null;
                return;
            }
            if (!ReferenceEquals(head, stoodOn))
            {
                stoodOn = head;
                stoodSince = now;
                stoodTold = false;
                return;
            }
            if (stoodTold || now - stoodSince < StandingNotice)
                return;
            stoodTold = true;
            Main.Notify($"AI engineer: {Name} has stood {StandingNotice / 60:F0} minutes on its order for {head.Label ?? "a waypoint"}: {status}.");
        }

        private float lastSpeed = float.NaN;
        private bool wasOnTrack = true;

        /// <summary>
        /// Logs what the engineer saw when the train derails, or stops much
        /// faster than any brake would (a collision): its leg and place on
        /// it, the switches ahead and how they lie, and the cars near.
        /// </summary>
        private void WatchForTrouble(TrainState state, float now)
        {
            var speed = (float)Math.Abs(state.SpeedTowardA);
            var before = lastSpeed;
            var slammed = !float.IsNaN(before) && before - speed > 3f;
            var derailed = wasOnTrack && !state.OnTrack;
            lastSpeed = speed;
            wasOnTrack = state.OnTrack;
            if (!slammed && !derailed)
                return;
            var b = new System.Text.StringBuilder();
            b.Append($"{Name}: {(derailed ? "DERAILED" : "SUDDEN STOP")} from {before * 3.6:F0} km/h; A {state.EndA}, B {state.EndB}; " +
                     $"leg {Engineer.LegIndex + 1}, progress {Engineer.Progress:F1}, stop at {Engineer.StopAt:F1}, status '{Engineer.Status}'");
            var route = Engineer.Route;
            if (route != null && Engineer.LegIndex < route.Legs.Count)
            {
                foreach (var sw in route.Legs[Engineer.LegIndex].Switches)
                    b.Append($"\n  switch {sw.Junction} wanted {sw.Branch} at {sw.AtDistance:F0} m, lies {world.SelectedBranch(sw.Junction)}");
            }
            var spawner = CarSpawner.Instance;
            if (spawner != null)
            {
                foreach (var car in spawner.AllCars)
                {
                    if (car == null || car.trainset == Loco.trainset)
                        continue;
                    var d = Vector3.Distance(car.transform.position, Loco.transform.position);
                    if (d < 60)
                        b.Append($"\n  {car.ID} {d:F0} m away, set {car.trainset?.id}, derailed {car.derailed}, front on {car.FrontBogie?.track?.name}, rear on {car.RearBogie?.track?.name}");
                }
            }
            Main.Warn(b.ToString());
            if (!derailed)
                return;
            Main.Notify($"AI engineer: {Name}'s train has derailed; the engineer holds it where it is.");
            CancelAssignment("the train derailed");
        }

        /// <summary>The consist as the engineer sees it.</summary>
        public TrainState Read()
        {
            var state = new TrainState();
            var set = Loco.trainset;
            if (set == null || set.cars.Count == 0)
                return state;
            var front = FrontEnd;
            var reverser = Controls.ReverserForward;
            if (reverser.HasValue)
                state.Reverser = reverser.Value ? front : front.Other();
            var endA = set.GetEndmost(true);
            var endB = set.GetEndmost(false);
            var onTrack = world.TryPlace(endA, out state.EndA, out state.OutwardA) & world.TryPlace(endB, out state.EndB, out state.OutwardB);
            var length = 0.0;
            var mass = 0.0;
            var locoMass = 0.0;
            var gripForce = 0.0;
            var power = 0;
            var hasCars = false;
            state.Supply = LinePowerReader.Read(Loco);
            var allLocosInMu = true;
            foreach (var car in set.cars)
            {
                if (car.IsLoco && car != Loco && !AreMuLinked(Loco, car))
                    allLocosInMu = false;
            }
            var minEcsSlideScale = 1.0f;
            foreach (var car in set.cars)
            {
                length += car.InterCouplerDistance;
                var isPower = IsPower(car);
                if (isPower)
                {
                    power++;
                    if (CarTypes.IsTender(car.carLivery))
                        state.TenderCars++;
                }
                else
                    hasCars = true;
                if (car.derailed)
                    onTrack = false;
                var m = car.massController != null ? car.massController.TotalMass : 0f;
                mass += m;
                var adh = car.adhesionController;
                if (adh != null && adh.wheelSlide > 0f)
                {
                    state.WheelSliding = true;
                    if (adh.wheelSlide > state.WheelSlideLevel)
                        state.WheelSlideLevel = adh.wheelSlide;
                    if (car.IsLoco)
                        state.LocoWheelSliding = true;
                }
                EcsAdhesionScale(car, out var carSlideScale, out _);
                if (carSlideScale < minEcsSlideScale)
                    minEcsSlideScale = carSlideScale;
                // Tenders and slugs brake with their engine's independent; MU-linked locos brake with this loco's independent.
                if (car == Loco
                    || (car.IsLoco && AreMuLinked(Loco, car))
                    || ((CarTypes.IsTender(car.carLivery) || CarTypes.IsSlug(car.carLivery)) && IsIndependentLinkedTenderOrSlug(car, Loco)))
                {
                    locoMass += m;
                }
                if (car.IsLoco)
                {
                    var slip = car.SimController != null ? car.SimController.wheelslipController : null;
                    // Only the lead and its MU partners contribute grip and power. All cars contribute mass.
                    if (car == Loco || AreMuLinked(Loco, car))
                    {
                        if (car != Loco && state.Supply.Interrupted())
                            state.Supply = state.Supply.WithPartner(LinePowerReader.Read(car));
                        var held = slip != null ? GripLimit(car, slip) : 0;
                        var unsandedGrip = held > 1f ? held / Math.Max(1f, slip.SandCoef) : 0;
                        gripForce += unsandedGrip;
                        state.WheelPower += WheelPower(car, unsandedGrip);
                    }
                    if (slip != null)
                    {
                        if (slip.IsWheelslipping)
                        {
                            state.Slipping = true;
                            if (slip.wheelslip > state.SlipLevel)
                                state.SlipLevel = slip.wheelslip;
                        }
                        if (slip.DrivingForce != null && !slip.IsEngineBraking)
                        {
                            var force = Math.Abs(slip.DrivingForce.generatedForce);
                            var limit = GripLimit(car, slip);
                            if (limit > 1f)
                            {
                                var share = force / limit;
                                var sandCoef = Math.Max(1f, slip.SandCoef);
                                if (share > state.GripShare)
                                    state.GripShare = share;
                                var unsanded = share * sandCoef;
                                if (unsanded > state.UnsandedGripShare)
                                    state.UnsandedGripShare = unsanded;
                            }
                        }
                    }
                    var sandBox = car.SimController != null && car.SimController.resourceContainerController != null
                        ? car.SimController.resourceContainerController.GetResourceContainer(LocoSim.Resources.ResourceContainerType.SAND)
                        : null;
                    if (sandBox != null)
                    {
                        var fill = (double)sandBox.normalizedReadOutPort.Value;
                        if (!state.SandLevel.HasValue || fill < state.SandLevel.Value)
                            state.SandLevel = fill;
                    }
                }
            }
            state.LocoMassShare = mass > 0 ? locoMass / mass : 0;
            state.TrainMass = mass;
            state.GripForce = gripForce;
            var wetNow = DV.Globals.G.GameParams.AdhesionInfluencedByWeather ? Weather.WetnessCached() : 0f;
            var wetMult = wetNow > 0f ? 1f - Mathf.Clamp01(wetNow / 0.5f) * 0.5f : 1f;
            state.RailAdhesion = Math.Max(0.2, Math.Min(1.0, (double)wetMult * minEcsSlideScale));
            state.RiseTowardA = length > 1 ? (endA.transform.position.y - endB.transform.position.y) / length : 0;
            state.MotorHeat = Motors != null ? Motors.Temperature : (Gearbox?.ThermalHeat ?? Thermal?.Temperature ?? 0);
            state.MotorAmpsShare = Motors?.AmpsShare ?? 0;
            state.HasMotorCurrent = Motors != null;
            state.DrivetrainMaxSpeed = Gearbox != null ? Gearbox.MaxSafeSpeedMs : 0;
            var v = endA.train.GetForwardSpeed();
            state.SpeedTowardA = endA.isFrontCoupler ? v : -v;
            state.PowerCut = Gearbox != null && Gearbox.WillCutPower(state.SpeedTowardA, Math.Abs(state.SpeedTowardA) < Engineer.StandingSpeed);
            state.Steam = Steam != null;
            state.SteamChest = Steam != null ? Steam.ChestPressure : double.NaN;
            state.SteamFeed = Steam != null ? Steam.FeedPressure : double.NaN;
            state.Length = length;
            state.CarCount = set.cars.Count;
            state.PowerCars = power;
            state.LocoFront = front;
            // cars[0] is end A's car. As Cut reckons it, the far end is the one with more cars beyond the loco (A on a tie).
            var locoIndex = set.cars.IndexOf(Loco);
            state.LocoEnd = locoIndex < set.cars.Count - 1 - locoIndex ? ConsistEnd.A : ConsistEnd.B;
            state.PowerAtFarEnd = IsPower(set.cars[state.LocoEnd == ConsistEnd.A ? set.cars.Count - 1 : 0]);
            state.Owner = set.id;
            state.OnTrack = onTrack;
            // A fire gone out stops nothing while there is steam, and it is a firing player's to light.
            state.CanMove = Controls.EngineRunning || (Steam != null && Steam.PlayerFires);
            state.CheckSupply();
            var brakeset = Loco.brakeSystem?.brakeset;
            // A light engine (only locos in MU with this loco and their tenders/slugs; any car or caboose is a train)
            // brakes on the independent alone unless the loco has no independent; the automatic stays a last-resort backup.
            var lightEngine = !hasCars && allLocosInMu && Controls.HasLocoBrake;
            var hasTrainBrake = Controls.HasTrainBrakeControl && brakeset != null && !lightEngine;
            var hasBackupTrainBrake = Controls.HasTrainBrakeControl && brakeset != null && lightEngine;
            var rbActive = BrakesMod.Active;
            state.LocoBrakeCylinderShare = rbActive
                ? Math.Max(0.0, Math.Min(1.0, BrakesMod.CylinderPressure(Loco) / ManualLapIndependent.MaxBar))
                : -1.0;
            state.Controls = new ControlCapabilities
            {
                HasTrainBrake = hasTrainBrake,
                HasBackupTrainBrake = hasBackupTrainBrake,
                HasDynamicBrake = Controls.HasDynamicBrake,
                SlowAir = hasTrainBrake && rbActive,
                ManualLapLocoBrake = BrakesMod.IsManualLapIndependent(Loco),
                ContinuousThrottle = Steam != null,
            };
            ReadAir(set, ref state);
            if (state.AmericanAir && !state.Controls.HasDynamicBrake && Math.Abs(state.SpeedTowardA) < Engineer.Tuning.StandingBelow
                && Math.Abs(state.RiseTowardA) >= Engineer.Tuning.GradeStartFrom && BrakesMod.PeriodRigging)
                ReadPeriodBraking(set, ref state);
            return state;
        }

        // Upper bound with cool brakes, charged reservoirs and dry rail.
        // A Period freight car has its tare weight's brake even when loaded.
        // The game applies MaxBrakingForcePerBogie / 11500 to each bogie's mass.
        // Never infer insufficient capacity from low cylinder or pipe pressure.
        private void ReadPeriodBraking(Trainset set, ref TrainState state)
        {
            double resistance = 0, gravity = 0;
            foreach (var car in set.cars)
            {
                var type = car.carLivery?.parentType;
                if (type == null || car.massController == null || car.Bogies == null || car.brakeSystem == null)
                    return;
                var mass = car.massController.TotalMass;
                var power = IsPower(car);
                if (mass <= 0 || type.mass <= 0 || type.brakes.MaxBrakingForcePerBogie <= 0
                    || (!power && (BrakesMod.Equipment(car) != "American" || car.cargoCapacity <= 0)))
                    return;
                double bogies = 0;
                foreach (var bogie in car.Bogies)
                {
                    if (bogie == null || bogie.rb == null)
                        return;
                    bogies += bogie.rb.mass;
                }
                if (bogies <= 0)
                    return;
                var forward = car.transform.forward;
                var alignment = Vector3.Dot(forward, Loco.transform.forward);
                if (Math.Abs(alignment) < 0.5)
                    return;
                gravity += mass * 9.81 * forward.y * Math.Sign(alignment);
                var rigging = power ? 1 : type.mass / (double)mass;
                var force = type.brakes.MaxBrakingForcePerBogie / 11500.0 * bogies * rigging;
                resistance += force + mass * 9.81 * type.RollingResistanceCoef;
            }
            state.FullBrakeResistance = resistance;
            state.GradePull = Math.Abs(gravity);
        }

        private static readonly List<MultipleUnitModule> MuQueue = new List<MultipleUnitModule>(8);
        private static readonly HashSet<MultipleUnitModule> MuSeen = new HashSet<MultipleUnitModule>();

        internal static bool AreMuLinked(TrainCar a, TrainCar b)
        {
            if (a == null || b == null || a == b)
                return false;
            var ma = a.muModule;
            var mb = b.muModule;
            if (ma == null || mb == null)
                return false;
            MuQueue.Clear();
            MuSeen.Clear();
            MuSeen.Add(ma);
            MuQueue.Add(ma);
            for (var i = 0; i < MuQueue.Count; i++)
            {
                var cur = MuQueue[i];
                var front = cur.FrontCable?.connectedTo?.muModule;
                if (front != null && MuSeen.Add(front))
                {
                    if (front == mb) return true;
                    MuQueue.Add(front);
                }
                var rear = cur.RearCable?.connectedTo?.muModule;
                if (rear != null && MuSeen.Add(rear))
                {
                    if (rear == mb) return true;
                    MuQueue.Add(rear);
                }
                var ch = cur.RemoteChannel;
                if (ch?.devices != null)
                {
                    foreach (var dev in ch.devices)
                        if (dev != null && MuSeen.Add(dev))
                        {
                            if (dev == mb) return true;
                            MuQueue.Add(dev);
                        }
                }
            }
            return false;
        }

        private static bool IsIndependentLinkedTenderOrSlug(TrainCar car, TrainCar loco)
        {
            if (car == null || loco == null)
                return false;
            var f = car.frontCoupler?.coupledTo?.train;
            if (f != null && (f == loco || (f.IsLoco && AreMuLinked(loco, f))))
                return true;
            var r = car.rearCoupler?.coupledTo?.train;
            if (r != null && (r == loco || (r.IsLoco && AreMuLinked(loco, r))))
                return true;
            return false;
        }

        private static double WheelPower(TrainCar car, double grip)
        {
            var components = car.SimController?.simFlow?.OrderedSimComps;
            if (components != null)
            {
                for (var i = 0; i < components.Count; i++)
                {
                    var component = components[i];
                    var watts = component is DieselEnginePowerSource source ? source.maxPower
                        : component is DieselEngineDirect direct ? direct.engineMaxPowerReadOut.Value : 0;
                    if (watts > 0)
                        return watts * 0.8; // Approximate transmission and auxiliary losses.
                }
            }
            // Steam and custom drives without a rating: assume full grip to 5 m/s.
            return grip * 5;
        }

        /// <summary>
        /// The loco's rail-grip force limit, N. While moving or slipping, the
        /// game's adhesion system updates <see cref="DV.Wheels.WheelslipController.TotalForceLimit"/>
        /// every frame; at a stand its ECS entity loses <c>IsMovingTag</c>, so
        /// the stored figure can be zero (fresh spawn) or stale (stopped dry
        /// or sanded). Then compute the same static limit from the loco's
        /// friction coefficient, weight per axle, sand, weather wetness, and pitch.
        /// </summary>
        private static float GripLimit(TrainCar car, DV.Wheels.WheelslipController slip)
        {
            var live = slip.TotalForceLimit;
            if (live > 1f && (car.GetAbsSpeed() > 0.05f || slip.IsWheelslipping))
                return live;
            var coef = car.carLivery?.parentType?.WheelslipFrictionCoef ?? 0f;
            var weightPerAxle = car.massController != null ? car.massController.WeightPerAxle : 0f;
            var axles = slip.NumberOfPoweredAxles;
            if (coef <= 0f || weightPerAxle <= 0f || axles <= 0)
                return live;
            var mult = Math.Max(1f, slip.SandCoef);
            var wet = DV.Globals.G.GameParams.AdhesionInfluencedByWeather ? Weather.WetnessCached() : 0f;
            if (wet > 0f)
                mult *= 1f - Mathf.Clamp01(wet / 0.5f) * 0.5f;
            EcsAdhesionScale(car, out _, out var ecsSlipScale);
            mult *= ecsSlipScale;
            var pitch = Mathf.Abs(car.transform.eulerAngles.x % 360f);
            if (pitch > 180f)
                pitch = Mathf.Abs(pitch - 360f);
            mult *= 1f - Mathf.Clamp(5f * Mathf.Clamp01(pitch * Mathf.Deg2Rad / 90f), 0f, 0.9999999f);
            var computed = coef * mult * weightPerAxle * axles;
            return computed > 1f ? computed : live;
        }

        /// <summary>
        /// Reads any live per-car ECS adhesion scaling (such as Dynamic Seasons' snowdrift
        /// or autumn rail-leaf modifiers on <see cref="AdhesionControllerSystem.StaticAdhesionCalculationData"/>)
        /// relative to the car type's dry baseline, with zero allocation.
        /// </summary>
        private static void EcsAdhesionScale(TrainCar car, out float slideScale, out float slipScale)
        {
            slideScale = 1f;
            slipScale = 1f;
            try
            {
                var entity = car?.entity;
                if (entity == null || !entity.IsConverted)
                    return;
                var em = entity.EntityManager;
                var ecsWorld = em.World;
                if (ecsWorld == null || !ecsWorld.IsCreated || !em.Exists(entity.Entity))
                    return;
                if (!entity.TryGetComponentData<AdhesionControllerSystem.StaticAdhesionCalculationData>().IsSome(out var data))
                    return;
                var parent = car.carLivery?.parentType;
                if (parent == null)
                    return;
                if (parent.WheelSlideFrictionCoef > 1e-4f && data.wheelSlideFrictionCoef > 0f)
                    slideScale = Mathf.Clamp(data.wheelSlideFrictionCoef / parent.WheelSlideFrictionCoef, 0.25f, 1f);
                if (parent.WheelslipFrictionCoef > 1e-4f && data.wheelslipFrictionCoef > 0f)
                    slipScale = Mathf.Clamp(data.wheelslipFrictionCoef / parent.WheelslipFrictionCoef, 0.25f, 1f);
            }
            catch (Exception)
            {
                // Entity may be torn down during despawn/unload; fall back to 1.0.
            }
        }

        /// <summary>
        /// The cars' air, for the engineer's check before it starts: the
        /// highest cylinder pressure and lowest pipe among the cars (gauge;
        /// the game keeps them absolute), and their hand brakes. Power is
        /// left out of the pressures (a loco's own brake holds the train while
        /// it waits, and a tender's cylinder copies its loco's, so it would
        /// read as a brake that never comes off) but not of the hand brakes:
        /// this loco's too, which the player may set after the engineer took over.
        /// A loco hauled on the train (<see cref="IsIdleLoco"/>) counts in the
        /// cylinders: its brake drags like a car's, and the engineer releases it.
        /// </summary>
        private void ReadAir(Trainset set, ref TrainState state)
        {
            var any = false;
            var anyAux = false;
            var european = state.Controls.SlowAir;
            var cylinder = 0.0;
            var idleCylinder = 0.0;
            var pipe = double.PositiveInfinity;
            var aux = double.PositiveInfinity;
            var handbrakes = 0;
            var handbrakeCars = 0;
            foreach (var car in set.cars)
            {
                var brakes = car != null ? car.brakeSystem : null;
                if (brakes == null)
                    continue;
                if (brakes.hasHandbrake && brakes.handbrakePosition > 0.01f)
                    handbrakes++;
                if (IsPower(car))
                {
                    // A hauled loco's brake is one the engineer releases (ReleaseIdleLocoBrakes), so it counts.
                    if (IsIdleLoco(car))
                        idleCylinder = Math.Max(idleCylinder, brakes.brakeCylinderPressure - 1.0);
                    continue;
                }
                any = true;
                european = european && BrakesMod.Equipment(car) == "European";
                if (brakes.hasHandbrake)
                    handbrakeCars++;
                cylinder = Math.Max(cylinder, brakes.brakeCylinderPressure - 1.0);
                pipe = Math.Min(pipe, brakes.brakePipePressure - 1.0);
                if (!BrakesMod.IsCutOut(car))
                {
                    var a = BrakesMod.AuxiliaryPressure(car);
                    if (!float.IsNaN(a))
                    {
                        anyAux = true;
                        aux = Math.Min(aux, a);
                    }
                }
            }
            // Cars not on the loco's air (no hoses to it) can't be released from the cab: only their hand brakes count.
            var onAir = any && state.Controls.HasTrainBrake;
            state.Controls.EuropeanCars = onAir && european;
            state.Controls.GraduatedRelease = state.Controls.EuropeanCars && BrakesMod.Equipment(Loco) == "European";
            state.AmericanAir = onAir && state.Controls.SlowAir && BrakesMod.Equipment(Loco) == "American";
            state.AirKnown = onAir || handbrakes > 0;
            state.CarCylinderMax = onAir ? Math.Max(cylinder, idleCylinder) : 0;
            state.CarPipeMin = onAir ? pipe : 5;
            state.AuxKnown = onAir && anyAux;
            state.CarAuxMin = state.AuxKnown ? aux : state.CarPipeMin;
            state.HandbrakesOn = handbrakes;
            state.HandbrakeCars = handbrakeCars;
        }

        // Stock Bogie.FixedUpdate tapers brake force below 0.1 m/s. On a
        // snowy 3% grade the train can balance gravity at 0.07 m/s, above
        // the bogie's static hold threshold. Restore only the missing share
        // of the actual rolling brake over this tick, never reverse a bogie.
        private void FinishGradeStop(ControlOutput controls, float dt)
        {
            foreach (var car in Loco.trainset.cars)
            {
                if (car == null || car.brakeSystem == null || car.brakeSystem.brakingFactor <= 0.5f || car.Bogies == null)
                    continue;
                foreach (var bogie in car.Bogies)
                {
                    var body = bogie != null ? bogie.rb : null;
                    if (body == null || body.isKinematic || bogie.isStoppedOnSlope)
                        continue;
                    var axis = bogie.transform.forward;
                    var speed = Vector3.Dot(body.velocity, axis);
                    var impulse = controls.GradeStopImpulse(speed, body.mass, bogie.brakingForce, dt);
                    if (impulse != 0)
                        body.AddForce(axis * impulse, ForceMode.Impulse);
                }
            }
        }

        // Freight cars whose hand brakes this session set to hold the train while charging on a grade.
        private readonly HashSet<TrainCar> holdHandbrakes = new HashSet<TrainCar>();

        /// <summary>Sets hand brakes on up to <paramref name="count"/> freight cars nearest the loco so the train can charge safely on a grade.</summary>
        internal void SetHandbrakes(int count)
        {
            var set = Loco != null ? Loco.trainset : null;
            if (set == null || count <= 0)
                return;
            var locoIndex = set.cars.IndexOf(Loco);
            if (locoIndex < 0)
                locoIndex = 0;
            var applied = 0;
            for (var step = 1; step < set.cars.Count && applied < count; step++)
            {
                for (var side = 0; side < 2 && applied < count; side++)
                {
                    var idx = side == 0 ? locoIndex + step : locoIndex - step;
                    if (idx < 0 || idx >= set.cars.Count)
                        continue;
                    var car = set.cars[idx];
                    if (car == null || IsPower(car))
                        continue;
                    var brakes = car.brakeSystem;
                    if (brakes == null || !brakes.hasHandbrake || brakes.handbrakePosition > 0.01f)
                        continue;
                    brakes.SetHandbrakePosition(1f);
                    holdHandbrakes.Add(car);
                    applied++;
                }
            }
            if (applied > 0)
                Main.Log($"{Name}: set {applied} hand brake{(applied == 1 ? "" : "s")} to hold the train while charging");
        }

        /// <summary>
        /// A loco on this one's train that it doesn't work: not MU-linked to it, and
        /// not driven or helping on its own. Its control valve applies its own
        /// independent lever as well as the train brake (#249).
        /// </summary>
        private bool IsIdleLoco(TrainCar car)
        {
            if (car == null || !car.IsLoco || car == Loco || AreMuLinked(Loco, car))
                return false;
            var other = Host.SessionFor(car, false);
            return other == null || (other.Helper == null && other.Engineer.Mode == EngineerMode.Off);
        }

        /// <summary>
        /// Takes off the independent brake of every loco on the train that this one
        /// doesn't work (not MU-linked, and not driven or helping on its own): a dead
        /// loco's main reservoir fills from the train line, and its control valve then
        /// applies its own independent lever as well as the train brake, so a parked
        /// loco left with it on drags the whole run unseen (#249: mredinius, "especially
        /// if one is not running"; the game's BrakeSystem.SimulateLocoControlValve).
        /// </summary>
        internal void ReleaseIdleLocoBrakes()
        {
            var set = Loco != null ? Loco.trainset : null;
            if (set == null)
                return;
            foreach (var car in set.cars)
            {
                if (!IsIdleLoco(car))
                    continue;
                var lever = car.SimController != null && car.SimController.controlsOverrider != null ? car.SimController.controlsOverrider.IndependentBrake : null;
                if (lever == null || lever.Value <= 0.05f)
                    continue;
                var was = lever.Value;
                lever.Set(0f);
                Main.Log($"{Name}: took off the independent brake on {car.ID} ({was:F2}), a loco on its train it doesn't work");
            }
        }

        /// <summary>Takes the hand brakes off the train's own cars (both those it set to charge and those left on the consist).</summary>
        internal void ReleaseHandbrakes()
        {
            var set = Loco != null ? Loco.trainset : null;
            if (set == null)
            {
                holdHandbrakes.Clear();
                return;
            }
            var released = 0;
            foreach (var car in set.cars)
            {
                var brakes = car != null ? car.brakeSystem : null;
                if (brakes == null || !brakes.hasHandbrake || brakes.handbrakePosition <= 0.01f)
                    continue;
                // A loco's by its cab control, so the wheel in the cab follows.
                var wheel = car.SimController != null && car.SimController.controlsOverrider != null ? car.SimController.controlsOverrider.Handbrake : null;
                if (wheel != null)
                    wheel.Set(0f);
                else
                    brakes.SetHandbrakePosition(0f);
                released++;
            }
            holdHandbrakes.Clear();
            if (released > 0)
                Main.Log($"{Name}: took off {released} hand brake{(released == 1 ? "" : "s")} on its train");
        }

        /// <summary>The outer coupler reached going out of a car's front, along its train.</summary>
        private static Coupler FrontLeadsTo(TrainCar car)
        {
            var c = car.frontCoupler;
            for (var guard = 0; guard < 1000 && c.coupledTo != null; guard++)
                c = c.coupledTo.GetOppositeCoupler();
            return c;
        }

        private Coupler EndCoupler(ConsistEnd end)
        {
            var set = Loco != null ? Loco.trainset : null;
            return set != null ? set.GetEndmost(end == ConsistEnd.A) : null;
        }

        // CoupleTo makes the new joint, but a mechanically linked cut can
        // have gaps in its own air line. Check once at the first stand after
        // merging, before the engineer can finish the pickup or trim the cut.
        private (Waypoint Order, Coupler Joint, Coupler Mate, int Count)? pickupAir;

        internal enum AirJoint { Leave, Connect, Open, Conflict }

        internal static AirJoint PickupAirAction(DV.Simulation.Brake.HoseAndCock a, DV.Simulation.Brake.HoseAndCock b)
        {
            if (a == null || b == null || ReferenceEquals(a, b))
                return AirJoint.Conflict;
            if (!a.IsHoseConnected && !b.IsHoseConnected)
                return AirJoint.Connect;
            if (a.connectedTo != b || b.connectedTo != a)
                return AirJoint.Conflict;
            return a.IsFullyConnected ? AirJoint.Leave : AirJoint.Open;
        }

        private void ConnectPickupAir(Coupler joint, int count)
        {
            for (var i = 0; i < count && joint != null; i++)
            {
                var mate = joint.coupledTo;
                if (mate == null || mate.coupledTo != joint || joint.train.trainset != Loco.trainset
                    || mate.train.trainset != Loco.trainset)
                    break;
                var action = PickupAirAction(joint.hoseAndCock, mate.hoseAndCock);
                if (action == AirJoint.Connect)
                {
                    joint.ConnectAirHose(mate, playAudio: true);
                    action = PickupAirAction(joint.hoseAndCock, mate.hoseAndCock);
                }
                if (action == AirJoint.Open)
                {
                    joint.IsCockOpen = true;
                    mate.IsCockOpen = true;
                }
                else if (action != AirJoint.Leave)
                {
                    Tell($"couldn't connect the air between {joint.train.ID} and {mate.train.ID}. Check their hoses");
                    break;
                }
                joint = mate.GetOppositeCoupler();
            }
        }

        private void Couple(ConsistEnd end, int targetOwner)
        {
            var set = Loco != null ? Loco.trainset : null;
            var coupler = EndCoupler(end);
            if (set == null || coupler == null || coupler.IsCoupled())
                return;
            // The scan can be half a second old. Check the actual coupler first.
            var target = coupler.GetFirstCouplerInRange(1.5f);
            if (target == null || target.train.trainset?.id != targetOwner || Mathf.Abs(target.train.GetForwardSpeed()) > World.MovingSpeed)
                return;
            if (Rescuing)
            {
                CoupleRescue(coupler, target, targetOwner);
                return;
            }
            var pickedUp = target.train.trainset.cars.Count;
            var was = set.id;
            // The stock convenience release happens on contact, before the
            // new train's mass, brake pipe or direction of travel is known.
            // Leave the cut secured until the departure check owns the release.
            CouplerLogic.CoupleFirstInRange(coupler, 1.5f, releaseHandbrakesOnCoupledCars: false);
            if (coupler.coupledTo != target)
                return;
            Engineer.ConfirmCoupling();
            if (Engineer.Queue.Count > 0)
                pickupAir = (Engineer.Queue[0], coupler, target, pickedUp);
            // As the game's own couplings do: a loco coupled on is linked for multiple-unit
            // working (the levers then follow this loco's; linking moves them, so what the
            // engineer last set is forgotten).
            MultipleUnitModule.ConnectCablesOfConnectedCouplersIfMultipleUnitSupported(coupler, coupler.coupledTo);
            Controls.Release();
            TrainChanged(was);
        }

        /// <summary>
        /// A coupling or a cut makes the game a new trainset with a new id,
        /// and the switches the engineer holds and the cars it owns in the
        /// index are under the old one: they are handed on at once, or it
        /// would be barred from its own switches for a few seconds and see
        /// its own cars as another train's.
        /// </summary>
        private void TrainChanged(int was)
        {
            var now = Loco != null && Loco.trainset != null ? Loco.trainset.id : was;
            if (now != was)
                world.HandOn(was, now);
            world.ScanCars();
        }

        /// <summary>
        /// Cuts cars off the end of the consist away from the loco (the end
        /// with more cars beyond it), never the loco itself, and sets their
        /// hand brakes if asked.
        /// </summary>
        private void Cut(CutRequest cut)
        {
            var set = Loco != null ? Loco.trainset : null;
            if (set == null)
                return;
            var was = set.id;
            var locoIndex = set.cars.IndexOf(Loco);
            if (locoIndex < 0)
                return;
            // cars[0] is end A's car: the far end is whichever has more cars between it and the loco.
            var fromA = locoIndex >= set.cars.Count - 1 - locoIndex;
            var c = set.GetEndmost(fromA);
            if (c == null)
                return;
            var cars = new List<TrainCar>();
            for (var i = 0; i < cut.Cars; i++)
            {
                var car = c.train;
                if (car == Loco)
                    break;
                cars.Add(car);
                var inner = c.GetOppositeCoupler();
                if (inner.coupledTo == null)
                    break;
                if (i == cut.Cars - 1)
                {
                    Uncouple(inner);
                    break;
                }
                c = inner.coupledTo;
            }
            if (cars.Count != cut.Cars || cars[0].trainset == Loco.trainset)
            {
                Main.Warn($"{Name}: couldn't confirm detaching {cut.Cars} cars");
                TrainChanged(was);
                return;
            }
            if (cut.SetHandbrakes)
            {
                foreach (var car in cars)
                    car.brakeSystem?.SetHandbrakePosition(1f);
            }
            Main.Notify($"AI engineer: {Name} left {cars.Count} car{(cars.Count == 1 ? "" : "s")}.");
            TrainChanged(was);
        }

        /// <summary>Uncouples as the game's own controls do: the multiple-unit cable across the cut comes apart too, or a loco left behind would go on answering this one's throttle.</summary>
        private static void Uncouple(Coupler coupler)
        {
            var other = coupler.coupledTo;
            CouplerLogic.Uncouple(coupler, applyHandbrakeToUncoupledCar: false);
            MultipleUnitModule.DisconnectCablesIfMultipleUnitSupported(coupler.train, coupler.isFrontCoupler, !coupler.isFrontCoupler);
            if (other != null)
                MultipleUnitModule.DisconnectCablesIfMultipleUnitSupported(other.train, other.isFrontCoupler, !other.isFrontCoupler);
        }

        /// <summary>
        /// The cars on the loco's other side: the side with fewer cars, which
        /// the engineer never cuts from (its cuts come off the far end).
        /// </summary>
        public List<TrainCar> OtherSide()
        {
            var list = new List<TrainCar>();
            var set = Loco != null ? Loco.trainset : null;
            if (set == null)
                return list;
            var cars = set.cars;
            var locoIndex = cars.IndexOf(Loco);
            if (locoIndex < 0)
                return list;
            var fromA = locoIndex >= cars.Count - 1 - locoIndex;
            if (fromA)
            {
                for (var k = locoIndex + 1; k < cars.Count; k++)
                    list.Add(cars[k]);
            }
            else
            {
                for (var k = locoIndex - 1; k >= 0; k--)
                    list.Add(cars[k]);
            }
            return list;
        }

        /// <summary>Uncouples every car on the loco's other side (<see cref="OtherSide"/>), hand brakes on if asked; how many came off.</summary>
        public int CutOtherSide(bool setHandbrakes)
        {
            var set = Loco != null ? Loco.trainset : null;
            if (set == null)
                return 0;
            var cars = OtherSide();
            if (cars.Count == 0)
                return 0;
            var next = cars[0];
            var coupler = Loco.frontCoupler != null && Loco.frontCoupler.coupledTo?.train == next ? Loco.frontCoupler
                : Loco.rearCoupler != null && Loco.rearCoupler.coupledTo?.train == next ? Loco.rearCoupler : null;
            if (coupler == null)
                return 0;
            var was = set.id;
            Uncouple(coupler);
            if (setHandbrakes)
            {
                foreach (var car in cars)
                    car.brakeSystem?.SetHandbrakePosition(1f);
            }
            TrainChanged(was);
            return cars.Count;
        }

        internal static string WhyUnsupported(TrainCar loco, ManualGearboxRig gearbox = null)
        {
            var flow = loco.SimController?.simFlow;
            if (flow == null)
                return "has no controls the engineer can work";
            if (ManualGearboxRig.HasManualTransmission(loco) && (gearbox ?? ManualGearboxRig.For(loco)) == null)
                return "has a manual gearbox that the engineer can't read";
            return null;
        }
    }
}
