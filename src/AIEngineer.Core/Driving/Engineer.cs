using System;
using System.Collections.Generic;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Driving
{
    /// <summary>The consist as the game side sees it each tick.</summary>
    public struct TrainState
    {
        /// <summary>End A's outer coupler and the direction out of the consist there.</summary>
        public TrackPosition EndA;
        public TrackDirection OutwardA;

        /// <summary>End B's outer coupler and the direction out of the consist there.</summary>
        public TrackPosition EndB;
        public TrackDirection OutwardB;

        /// <summary>Coupler to coupler, m.</summary>
        public double Length;

        /// <summary>Speed toward end A, m/s; negative toward B.</summary>
        public double SpeedTowardA;

        public int CarCount;

        /// <summary>How many of those cars are power (locos, tenders, slugs); the engineer's own loco is always one, so 0 reads as 1.</summary>
        public int PowerCars;

        /// <summary>Tenders count toward train length and braking, but never contribute tractive effort.</summary>
        public int TenderCars;

        /// <summary>Whether the car at the end away from the loco is power too: then neither way is shoving.</summary>
        public bool PowerAtFarEnd;

        /// <summary>The cars the power is moving: what a train carries, and all that can be cut off.</summary>
        public int WagonCount => Math.Max(0, CarCount - Math.Max(1, PowerCars));

        /// <summary>Power alone: a loco, with any tender, second unit, or slug.</summary>
        public bool LightEngine => WagonCount == 0;

        /// <summary>The end whose leading is shoving cars; null running light or with power at both ends.</summary>
        public ConsistEnd? ShovingEnd => LightEngine || PowerAtFarEnd ? (ConsistEnd?)null : LocoEnd.Other();

        /// <summary>The end the reverser drives toward as it stands now; null in neutral or unknown.</summary>
        public ConsistEnd? Reverser;

        /// <summary>The consist end lying ahead of the loco's front (the way its reverser calls forward).</summary>
        public ConsistEnd LocoFront;

        /// <summary>The consist end nearer the loco; with no cars, either.</summary>
        public ConsistEnd LocoEnd;

        /// <summary>Whose the consist's cars are in the occupancy index (it changes as cars couple and part).</summary>
        public int Owner;

        /// <summary>Whether every car is on the rails and found on the network.</summary>
        public bool OnTrack;

        /// <summary>Whether the loco can move under power (engine running, or able to be started).</summary>
        public bool CanMove;
        public LinePower Supply;

        public void CheckSupply()
        {
            if (!Supply.Interrupted())
                return;
            // Keep routing and braking through a neutral gap. A stationary
            // train must wait on its brakes with the original order intact.
            PowerCut = true;
            CanMove = Math.Abs(SpeedTowardA) >= Engineer.StandingSpeed;
        }

        /// <summary>Whether a loco's driven wheels are slipping.</summary>
        public bool Slipping;

        /// <summary>Worst loco wheelslip severity (0..1); 0 when unknown or not slipping.</summary>
        public double SlipLevel;

        /// <summary>The loco's traction motor temperature, °C; 0 if it has none.</summary>
        public double MotorHeat;

        /// <summary>The most grip-limited loco's driving force as a share of the rail's grip; 0 when unknown.</summary>
        public double GripShare;

        /// <summary>The same driving force as a share of the rail's unsanded grip; 0 when unknown.</summary>
        public double UnsandedGripShare;

        /// <summary>The loco's traction generator current as a share of its limit; 0 if it has none.</summary>
        public double MotorAmpsShare;

        /// <summary>Whether the loco has traction motors whose current is read (<see cref="MotorAmpsShare"/>), so <see cref="MotorHeat"/> is theirs.</summary>
        public bool HasMotorCurrent;

        /// <summary>How much higher end A stands than end B, over the train's length: the grade it stands on toward A.</summary>
        public double RiseTowardA;
        /// <summary>Newtons, zero when the rigging or consist is unknown.</summary>
        public double FullBrakeResistance;
        public double GradePull;

        /// <summary>Whether the loco runs on steam, so there are no motors to rest.</summary>
        public bool Steam;

        /// <summary>A steam loco's steam chest pressure, absolute bar; NaN when not read.</summary>
        public double SteamChest;

        /// <summary>The pressure its chest fills from (the boiler's), absolute bar; NaN when not read.</summary>
        public double SteamFeed;

        /// <summary>The train's mass, kg; 0 when unknown.</summary>
        public double TrainMass;

        /// <summary>The driven locos' rail grip limit now, unsanded, N; 0 when unknown.</summary>
        public double GripForce;

        /// <summary>Estimated sustained power at the rail in watts, zero if unknown.</summary>
        public double WheelPower;

        public ControlCapabilities Controls;

        /// <summary>Whether the air figures below were read: the train has cars with brakes.</summary>
        public bool AirKnown;

        /// <summary>The highest brake cylinder pressure among the cars (not the locos, whose own brake holds them), bar gauge.</summary>
        public double CarCylinderMax;

        /// <summary>The lowest brake pipe pressure among the cars, bar gauge.</summary>
        public double CarPipeMin;

        /// <summary>The lead valve feeds an American 5 bar brake pipe under Realistic Brakes.</summary>
        public bool AmericanAir;

        /// <summary>Whether the cars' auxiliary reservoirs were read (Realistic Brakes air).</summary>
        public bool AuxKnown;

        /// <summary>The lowest auxiliary reservoir pressure among cut-in cars, bar gauge.</summary>
        public double CarAuxMin;

        /// <summary>How many of the cars have a hand brake on.</summary>
        public int HandbrakesOn;

        /// <summary>How many non-power cars in the consist have a hand brake (0 when unknown, falling back to <see cref="WagonCount"/>).</summary>
        public int HandbrakeCars;

        /// <summary>The locos' (and tenders'/MU partners') share of the train's mass, 0 to 1 (1 running light; 0 when unknown).</summary>
        public double LocoMassShare;

        /// <summary>Engine brake cylinder pressure as a share of full independent (0..1); negative when unknown or stock air.</summary>
        public double LocoBrakeCylinderShare;

        /// <summary>Safe drivetrain speed cap from a manual gearbox's top gear (or neutral engagement limit), m/s; 0 for no cap.</summary>
        public double DrivetrainMaxSpeed;

        /// <summary>Whether traction power is currently suppressed by a manual gearbox shift or neutral engagement.</summary>
        public bool PowerCut;

        /// <summary>Effective rail adhesion factor relative to dry rail, 0.2 to 1.0 (0 treated as 1.0 dry).</summary>
        public double RailAdhesion;

        /// <summary>Whether any car or loco in the consist is currently in wheel slide while braking.</summary>
        public bool WheelSliding;

        /// <summary>Worst wheel slide severity across the consist (0..1); 0 when not sliding.</summary>
        public double WheelSlideLevel;

        /// <summary>Whether a locomotive in the consist is currently in wheel slide.</summary>
        public bool LocoWheelSliding;

        /// <summary>Lowest sandbox fill share (0..1) across powered locos; null when unknown.</summary>
        public double? SandLevel;
    }

    /// <summary>What the engineer needs of the world: the network, the switches, and who stands where.</summary>
    public interface IEngineerWorld
    {
        TrackGraph Graph { get; }

        Router Router { get; }

        OccupancyIndex Occupancy { get; }

        /// <summary>Which engineers drive, and which train holds each up: for two met face to face. Null where nothing drives (a frozen copy for planning).</summary>
        MeetBoard Meets { get; }

        int SelectedBranch(int junction);

        bool CanThrow(int junction, int owner);

        /// <summary>
        /// Whether another train's cars stand at rest across the switch's
        /// points: it can't be thrown until someone moves them, where a
        /// hold or a passing train only wants waiting for.
        /// </summary>
        bool Jammed(int junction, int owner);

        /// <summary>
        /// Whether anything at all, the engineer's own train included, is
        /// across the switch's points: it must not be thrown this moment
        /// (the game has no interlocking; a switch thrown under a car
        /// splits the train).
        /// </summary>
        bool PointsOccupied(int junction);

        void Throw(int junction, int branch, int owner);

        void Reserve(int junction, int owner);
    }

    /// <summary>Optional diagnostics only. An unavailable switch is not by itself proof of a crew dependency.</summary>
    public interface ISwitchBlockers
    {
        int? SwitchBlocker(int junction, int owner);
    }

    /// <summary>Which switches a route may count on, as every route request asks them.</summary>
    public static class SwitchRules
    {
        /// <summary>What a switch that can't be thrown just now costs a route, m: less than any real way round, so the train waits at it.</summary>
        public const double HeldCost = 300;

        /// <summary>
        /// Whether a route may pass the switch by this branch at all: as it
        /// lies, or thrown if no cars at rest jam its points; and never with
        /// cars at rest fouling it from another branch, which the engineer
        /// would stop short of for good (<see cref="Fouling"/>).
        /// </summary>
        public static bool Usable(IEngineerWorld world, int junction, int branch, int owner) =>
            (world.SelectedBranch(junction) == branch || !world.Jammed(junction, owner)) && !Fouled(world, junction, branch, owner);

        public static bool Fouled(IEngineerWorld world, int junction, int branch, int owner) =>
            Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, junction, branch, owner, standingOnly: true);

        /// <summary>The cost of a switch that would have to be waited for: held by another engineer, or with a train moving near it.</summary>
        public static double Penalty(IEngineerWorld world, int junction, int branch, int owner) =>
            world.SelectedBranch(junction) == branch || world.CanThrow(junction, owner) ? 0 : HeldCost;
    }

    /// <summary>What the engineer does this tick.</summary>
    public struct EngineerOutput
    {
        /// <summary>The end to drive toward; null leaves the reverser where it is.</summary>
        public ConsistEnd? Toward;

        public ControlOutput Controls;

        /// <summary>Set when the engineer wants cars cut off this tick.</summary>
        public CutRequest? Cut;

        /// <summary>Set when the engineer wants to couple to what its leading end touches.</summary>
        public ConsistEnd? CoupleAt;
        public int CoupleOwner;

        /// <summary>Whether the engineer has hold of the controls at all.</summary>
        public bool Active;

        /// <summary>Set when the train's own cars have hand brakes on that must come off before it can start.</summary>
        public bool ReleaseHandbrakes;

        /// <summary>Number of additional freight-car hand brakes to set on the train this tick before releasing air to charge on a grade.</summary>
        public int SetHandbrakes;
    }

    public sealed class EngineerSettings
    {
        /// <summary>The top speed in Waypoints mode, m/s.</summary>
        public double MaxSpeed = 50 / 3.6;

        /// <summary>The top speed for Yard moves and the last stretch to a coupling, m/s.</summary>
        public double YardSpeed = 12 / 3.6;

        /// <summary>The speed to touch cars at when coupling, m/s.</summary>
        public double CouplingSpeed = 0.8;

        /// <summary>
        /// The most a coupling's last 50 m are run at, m/s (a fast walk):
        /// slow enough that a brake that is late, or a grade, still leaves
        /// the train at coupling speed when it touches.
        /// </summary>
        public double CouplingRunInSpeed = 1.6;

        /// <summary>How far short of standing cars the engineer stops, m.</summary>
        public double CarGap = 8;

        public bool RelineConductorSwitches;

        /// <summary>How far short of a switch it can't set it stops, m.</summary>
        public double SwitchStandoff = 15;

        /// <summary>How far short of a buffer stop it stops when running on the switches as set, m.</summary>
        public double BufferStandoff = 3;

        /// <summary>The limit through any switch, m/s; zero for none beyond the track's own.</summary>
        public double JunctionSpeed = 0;

        /// <summary>The planned deceleration and brake delay with cars, and running light.</summary>
        public BrakingModel TrainBraking = new BrakingModel(0.25, 4);
        public BrakingModel LightBraking = new BrakingModel(0.45, 1.5);

        /// <summary>
        /// The same with cars on Realistic Brakes: an application takes
        /// seconds to reach the cars, and a loaded car on American
        /// equipment brakes with its empty force (about 0.18 m/s² at full
        /// service on Period loading).
        /// </summary>
        public BrakingModel SlowAirBraking = new BrakingModel(0.12, 10);

        /// <summary>The cars' brake pipe must be up to this before the train starts, bar gauge (charged is 5).</summary>
        public double ChargedPipe = 4.2;

        /// <summary>Allow 0.1 bar below the American feed valve for pressure loss along the train.</summary>
        public double AmericanChargedPipe = 4.9;

        /// <summary>
        /// Before starting down a grade under Realistic Brakes, every cut-in car's auxiliary reservoir
        /// must charge to at least this (bar gauge; safely below Realistic Brakes' 4.8 bar minimum setting),
        /// so the train doesn't enter a steep descent on half-charged reservoirs.
        /// </summary>
        public double ChargedAuxDownhill = 4.6;

        /// <summary>A car's cylinders under this count as released, bar gauge (Realistic Brakes brakes nothing below 0.5).</summary>
        public double ReleasedCylinder = 0.35;

        /// <summary>Waiting longer than this for the brakes, s, the engineer says so: a hose apart or an angle cock shut.</summary>
        public double AirWaitWarning = 600;

        /// <summary>
        /// Seconds without at least <see cref="AirStallMinRise"/> bar of pressure gain while charging
        /// before warning that an angle cock may be shut or a hose parted (re-arms if pressure rises again).
        /// </summary>
        public double AirStallSeconds = 90;
        public double AirStallMinRise = 0.05;

        /// <summary>
        /// Maximum distance, m, a train may creep during one air-charge wait with every hand brake
        /// already set before the engineer reapplies, holds, and refuses to charge there.
        /// </summary>
        public double MaxAirWaitCreep = 15;

        /// <summary>
        /// A brake cylinder left this full (bar) with the line charged and the
        /// hand brakes off, and no lower for <see cref="LingerSeconds"/>, is a
        /// brake that won't come off all the way (Realistic Brakes, a car that
        /// wants bleeding): the train goes anyway, and says so.
        /// </summary>
        public double LingeringCylinder = 1.0;

        public double LingerSeconds = 90;

        /// <summary>
        /// Seconds before a second attempt to plan when no route was found;
        /// each failure after doubles the wait, up to
        /// <see cref="ReplanIntervalMax"/> (a search that fails is the
        /// dearest kind: it looks everywhere).
        /// </summary>
        public double ReplanInterval = 3;
        public double ReplanIntervalMax = 60;

        /// <summary>Seconds stopped short of something before trying another route.</summary>
        public double BlockedReplanAfter = 20;

        /// <summary>
        /// Met face to face with another engineer's train, the one not giving
        /// way waits this many times <see cref="BlockedReplanAfter"/> before
        /// looking for a way round itself: the other looks first.
        /// </summary>
        public double MeetHoldFactor = 3;

        /// <summary>Seconds at most a train stood aside waits for the one it gave way to, before going on anyway.</summary>
        public double PassWaitMax = 300;

        /// <summary>How far round a train given way looks for a track to step aside onto, m of track.</summary>
        public double StepAsideReach = 3000;
    }

    /// <summary>Stable reasons for dispatch decisions, independent of the displayed wording.</summary>
    public enum EngineerReason
    {
        None, OffTrack, NoPower, PositionsUnknown, MissingCars, Air, Traction, CannotHold,
        CarsAhead, SwitchBlocked, GivingWay, NoRoute, GoalUnderTrain, BadTrack, RouteFouled,
        WrongArrival, ScheduledWait, ExternalHold, CouplingFailed, RequestedHold, WaitImpossible
    }

    /// <summary>
    /// One AI engineer, for one consist. Engine-free: the game side feeds
    /// it the train's state a few times a second and applies what it
    /// returns. Owns its orders, its route, and the leg it is on.
    /// </summary>
    public sealed class Engineer
    {
        private const double LocateTolerance = 3;

        private readonly List<Waypoint> queue = new List<Waypoint>();
        private readonly SpeedController controller = new SpeedController();

        /// <summary>The speed controller's tuning (the self-test compares settings by it).</summary>
        public ControlTuning Tuning => controller.Tuning;
        private int owner;

        private TrackGraph lastGraph;
        private Route route;
        private int legIndex;
        private SpeedPlanner planner;
        private int pieceHint;
        private double clock;
        // A moving hold resets the speed controller each tick. Keep S-6 recovery across those resets.
        private double independentCeiling = 1;
        private double lastPlanAttempt = double.NegativeInfinity;
        private int planFailures;
        private int failedStamp;
        private (EngineerReason Reason, string Text) retryExplanation;
        private double blockedSince = double.NaN;
        private bool avoidOccupied;

        // Met another engineer's train face to face (MeetBoard). The train it gives way to, while it looks for
        // a way round or a place to step aside; the place, a detour taken before the order goes on; and,
        // having stepped aside, the train it waits to see past before setting off again.
        private MeetBoard board;
        private int givingWayTo = -1;
        private Waypoint detour;
        private int waitingToPass = -1;
        private double passWaitSince = double.NaN;
        private double passCheckAt = double.NegativeInfinity;
        private int asideFor = -1;
        private int metWith = -1;
        private bool metGives;

        // The way on it gave up to look for a way round a train met: while it has no other, that train still
        // sees by it which line has to be cleared. And whether it looked and found nowhere to go itself.
        private Route metRoute;
        private int metLeg;
        private int metPiece;
        private bool nowhereToGo;

        /// <summary>Preference at the next meet. Both crews keep their decision during a maneuver.</summary>
        public MeetPreference MeetPreference { get; set; }
        internal int? ChosenSiding { get; private set; }
        public int? ReservedSiding => ChosenSiding.HasValue && board != null
            && board.TryGet(owner, out var crew, out _, out _) && ReferenceEquals(crew, this) ? ChosenSiding : null;

        /// <summary>Seconds between looks, stood aside, at whether the train given way to has passed.</summary>
        public const double PassCheckInterval = 2;

        /// <summary>Tracks round a train given way tried as places to step aside onto, nearest first.</summary>
        public const int StepAsideTries = 8;

        private double waitUntil = double.NaN;
        private int carsAtOrderStart = -1;

        /// <summary>The Couple order at the head of the queue has coupled: it finishes where the train stands.</summary>
        private bool coupledHere;
        private int? expectedCarsAfterCut;

        private bool actionIssued;
        private double waypointAt;
        private bool approachingCut;

        // The extra rail past a pickup is a search window. Only a confirmed
        // target replaces the waypoint as the expected end of the final leg.
        internal double FinalLegGoal => approachingCut ? StopAt : waypointAt;
        internal bool OnMeetDetour => detour != null || waitingToPass >= 0 || givingWayTo >= 0;

        private double couplingSince = double.NaN;
        private double airWaitSince = double.NaN;
        private bool airWarned;

        // The end the reverser was last set toward; null when unknown (after Off).
        private ConsistEnd? lastToward;

        /// <summary>How far past a Couple waypoint the engineer looks for cars, m: ten car lengths.</summary>
        public const double CoupleSearch = 122;

        /// <summary>How far short of a Couple waypoint cars still count as the ones to couple to, m.</summary>
        public const double CoupleReachBack = 40;

        /// <summary>Within this of the cars, the couplers are in reach, m.</summary>
        public const double CoupleReach = 1.2;

        /// <summary>Seconds in reach without coupling before giving up.</summary>
        public const double CouplingTimeout = 10;

        /// <summary>Within this of the cars a coupling's run in is at <see cref="EngineerSettings.CouplingRunInSpeed"/> or less, and held closely to its target, m.</summary>
        public const double CoupleRunIn = 50;

        /// <summary>The run in is down to coupling speed this far short of the cars, m.</summary>
        public const double CoupleSettle = 5;

        /// <summary>A stop that ran past its waypoint by no more than this still counts as there, m: further, and it plans the way back.</summary>
        public const double OvershootLimit = 30;

        /// <summary>Switches are set within the braking distance plus this, m, and never further out than needed.</summary>
        public const double SwitchReachMargin = 100;
        public const double SwitchReachMin = 150;

        /// <summary>Moving faster than this against the way it should go, m/s, the engineer stops the train first.</summary>
        public const double WrongWaySpeed = 0.3;

        /// <summary>Slower than this the train stands, and the reverser may be moved, m/s.</summary>
        public const double StandingSpeed = 0.05;

        // Road and Yard moves: a leg walked along the switches as set.
        private RouteLeg walk;
        private WalkEnd walkEnd;
        private SpeedPlanner walkPlanner;
        private int walkHint;
        private double walkedAt = double.NegativeInfinity;

        public Engineer(EngineerSettings settings = null)
        {
            Settings = settings ?? new EngineerSettings();
        }

        public EngineerSettings Settings { get; }

        public EngineerMode Mode { get; private set; }

        /// <summary>The end Road and Yard moves head for.</summary>
        public ConsistEnd Toward { get; private set; } = ConsistEnd.A;

        /// <summary>Road mode's speed, m/s.</summary>
        public double RoadSpeed { get; private set; }

        /// <summary>Yard mode's distance still to go when ordered, m.</summary>
        public double YardDistance { get; private set; }

        public IReadOnlyList<Waypoint> Queue => queue;

        // Only the player's ordinary stops may rotate. An edit ends repetition
        // so a later coupling, crew assignment or release never runs twice.
        public bool RepeatStops { get; private set; }
        public bool CanRepeatStops => Mode == EngineerMode.Waypoints && queue.Count >= 2 &&
            queue.TrueForAll(w => w.Action == WaypointAction.Stop && !w.Here &&
                w.WaitCondition == null && w.Outcome == OrderOutcome.None);

        public void SetRepeatStops(bool enabled) => RepeatStops = enabled && CanRepeatStops;

        public Route Route => route;

        public int LegIndex => legIndex;

        /// <summary>The leg currently being driven (active route leg in Waypoints mode, or walked leg in Road/Yard mode).</summary>
        public RouteLeg ActiveLeg =>
            Mode == EngineerMode.Waypoints && route != null && legIndex >= 0 && legIndex < route.Legs.Count
                ? route.Legs[legIndex]
                : (Mode == EngineerMode.Road || Mode == EngineerMode.Yard) ? walk : null;

        /// <summary>The segment index hint along <see cref="ActiveLeg"/> where the leading end was last located.</summary>
        public int ActivePieceHint => Mode == EngineerMode.Waypoints ? pieceHint : walkHint;

        /// <summary>Whether the engineer is currently held from starting (external hold, air brake wait, or stall rest).</summary>
        public bool HoldingForStart => Paused || Holding != null || controller.WaitingForAir || controller.Resting;

        /// <summary>The leading end's distance along the current leg (or walk).</summary>
        public double Progress { get; private set; }

        /// <summary>Where it means to stop on the current leg (or walk), m along it.</summary>
        public double StopAt { get; private set; }

        public double TargetSpeed { get; private set; }

        /// <summary>How far the train takes to stop from its speed now, as planned for, m (Waypoints mode).</summary>
        public double StoppingDistance { get; private set; }

        private string statusText = "Off";
        public string Status
        {
            get => statusText;
            private set
            {
                statusText = value;
                Reason = EngineerReason.None;
                blockage = default;
            }
        }

        public EngineerReason Reason { get; private set; }
        // Retain the physical stop, not just the ID. A replan can reject an
        // occupied track entirely, leaving no current route during retry backoff.
        private struct Blockage
        {
            internal int? Other;
            internal TrackGraph Graph;
            internal RouteLeg Leg;
            internal TrackPosition Front;
            internal int Owner, Piece;
            internal double Progress, Range;
            internal SwitchSetting? Switch;
            internal double FoulingReach;
        }

        private Blockage blockage;
        // Keep the last failed search's evidence separate from the current
        // display. It is never published again without a complete scan.
        private Blockage retryStop;
        public int? BlockingTrain => blockage.Other;

        /// <summary>Recheck the same obstruction against the latest completed scan.
        /// Never infer a dependency from a failed search or from a stale reservation.</summary>
        public int? ConfirmedBlocker(in TrainState train, IEngineerWorld world)
        {
            if (!blockage.Other.HasValue || Paused || Holding != null || !train.OnTrack || !train.CanMove
                || !(Math.Abs(train.SpeedTowardA) < StandingSpeed) || train.Owner != blockage.Owner
                || world.Occupancy.ScanIncomplete || world.Graph != blockage.Graph)
                return null;
            var front = blockage.Leg.Leader == ConsistEnd.A ? train.EndA : train.EndB;
            if (front.Track != blockage.Front.Track || !(Math.Abs(front.Offset - blockage.Front.Offset) < 1))
                return null;
            var other = BlockerAt(blockage, world);
            return other == blockage.Other && !world.Occupancy.IsMoving(blockage.Other.Value) ? other : null;
        }

        private static int? BlockerAt(in Blockage stop, IEngineerWorld world)
        {
            int id;
            if (stop.Switch is SwitchSetting sw)
            {
                if (stop.FoulingReach <= 0)
                    return world.SelectedBranch(sw.Junction) == sw.Branch ? null
                        : (world as ISwitchBlockers)?.SwitchBlocker(sw.Junction, stop.Owner);
                Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, sw.Junction, sw.Branch,
                    stop.Owner, out id, stop.FoulingReach);
            }
            else
                world.Occupancy.FirstAhead(stop.Leg, stop.Progress, stop.Piece, stop.Range, stop.Owner, out id);
            return id >= 0 && id != stop.Owner ? id : (int?)null;
        }

        public bool RouteUnavailable => Reason == EngineerReason.NoRoute || Reason == EngineerReason.GoalUnderTrain
            || Reason == EngineerReason.RouteFouled || Reason == EngineerReason.WrongArrival;

        private void Explain(EngineerReason reason, string text)
        {
            Status = text;
            Reason = reason;
        }

        // ---- Orders ----

        /// <summary>The adapter verified that the requested couplers actually joined.</summary>
        public void ConfirmCoupling() => coupledHere = true;

        public bool Paused { get; private set; }

        public bool Pause()
        {
            if (Paused || Mode == EngineerMode.Off || Mode == EngineerMode.Helper)
                return false;
            Paused = true;
            holdTarget = double.PositiveInfinity;
            board?.Leave(owner, this);
            Explain(EngineerReason.RequestedHold, "Holding by request");
            TargetSpeed = 0;
            return true;
        }

        /// <summary>Continue from the live stop, preserving actions already issued and time left at a stop.</summary>
        public bool TryResume(TrainState train, IEngineerWorld world)
        {
            if (!Paused || !train.OnTrack || world.Occupancy.ScanIncomplete || !(Math.Abs(train.SpeedTowardA) < StandingSpeed))
                return false;
            if (Mode == EngineerMode.Yard && walk != null)
            {
                // Include the distance rolled while braking. Losing the path must never
                // start the full measured move again from a different location.
                var front = Toward == ConsistEnd.A ? train.EndA : train.EndB;
                YardDistance = walk.StillConnected(world.Graph) && walk.TryLocate(front, walkHint, LocateTolerance, out var at, out _)
                    ? Math.Max(0, YardDistance - Math.Max(0, at)) : 0;
            }
            if (!actionIssued && !coupledHere && double.IsNaN(waitUntil)
                && (route == null || legIndex < route.Legs.Count))
                ClearRoute();
            Paused = false;
            Status = "Resuming";
            return true;
        }

        public void SetOff()
        {
            Paused = false;
            MeetPreference = MeetPreference.Auto;
            Mode = EngineerMode.Off;
            lastToward = null;
            // A cut can already have happened while its order is still waiting for confirmation.
            ClearQueue();
            Status = "Off";
        }

        /// <summary>A helper on a doubleheaded train: the queue let go; the game side works the controls and says what it is doing.</summary>
        public void SetHelper(string status)
        {
            Paused = false;
            MeetPreference = MeetPreference.Auto;
            Mode = EngineerMode.Helper;
            RepeatStops = false;
            queue.Clear();
            ClearRoute();
            Status = status;
        }

        /// <summary>What a helper is doing, as its driver says.</summary>
        public void SetHelperStatus(string status)
        {
            if (Mode == EngineerMode.Helper)
                Status = status;
        }

        public void SetRoad(ConsistEnd toward, double speed)
        {
            RoadSpeed = Math.Max(0, speed);
            if (Mode == EngineerMode.Road && Toward == toward)
                return;
            RepeatStops = false;
            Mode = EngineerMode.Road;
            Toward = toward;
            ClearRoute();
        }

        /// <summary>
        /// Re-aims a Road or Yard move at the same way under another name:
        /// a coupling can swap which end of the consist is A. A yard move
        /// keeps only the distance it has still to go.
        /// </summary>
        public void SetToward(ConsistEnd toward)
        {
            if (toward == Toward || (Mode != EngineerMode.Road && Mode != EngineerMode.Yard))
                return;
            if (Mode == EngineerMode.Yard && walk != null)
                YardDistance = Math.Max(0, YardDistance - Progress);
            Toward = toward;
            walk = null;
            walkPlanner = null;
            walkedAt = double.NegativeInfinity;
        }

        public void SetYard(ConsistEnd toward, double distance)
        {
            RepeatStops = false;
            Mode = EngineerMode.Yard;
            Toward = toward;
            YardDistance = Math.Max(0, distance);
            ClearRoute();
        }

        /// <summary>Waypoints mode: works the queue, holding the train while it's empty.</summary>
        public void SetWaypoints()
        {
            if (Mode == EngineerMode.Waypoints)
                return;
            Mode = EngineerMode.Waypoints;
            ClearRoute();
        }

        /// <summary>Replaces the queue with one waypoint.</summary>
        public void GoTo(Waypoint waypoint)
        {
            RepeatStops = false;
            queue.Clear();
            Enqueue(waypoint);
        }

        public void Enqueue(Waypoint waypoint)
        {
            if (waypoint == null)
                throw new ArgumentNullException(nameof(waypoint));
            var wasEmpty = queue.Count == 0;
            RepeatStops = false;
            queue.Add(waypoint);
            if (Mode != EngineerMode.Waypoints)
            {
                Mode = EngineerMode.Waypoints;
                ClearRoute();
            }
            else if (wasEmpty)
            {
                ClearRoute();
            }
        }

        /// <summary>Puts an order ahead of the queue: the one at its head starts again after it.</summary>
        public void PutFirst(Waypoint waypoint)
        {
            if (waypoint == null)
                throw new ArgumentNullException(nameof(waypoint));
            RepeatStops = false;
            queue.Insert(0, waypoint);
            if (Mode != EngineerMode.Waypoints)
                Mode = EngineerMode.Waypoints;
            ClearRoute();
        }

        /// <summary>Puts an order at a place in the queue; at its head, the order there starts again after it.</summary>
        public void InsertAt(int index, Waypoint waypoint)
        {
            if (waypoint == null)
                throw new ArgumentNullException(nameof(waypoint));
            index = Math.Max(0, Math.Min(queue.Count, index));
            if (index == 0)
            {
                PutFirst(waypoint);
                return;
            }
            RepeatStops = false;
            queue.Insert(index, waypoint);
        }

        /// <summary>Once a coupling or cut has taken effect, replaying the head is unsafe.</summary>
        public bool CanRestoreQueue => !actionIssued && !coupledHere && (queue.Count == 0 || queue[0].Outcome == OrderOutcome.None);

        public bool CanUndo(Waypoint order, bool appended)
        {
            if (Mode != EngineerMode.Waypoints || order == null || order.Outcome != OrderOutcome.None)
                return false;
            var index = queue.IndexOf(order);
            return index >= 0 && (index > 0 || CanRestoreQueue) && (appended || queue.Count == 1);
        }

        /// <summary>Undo an append by identity. Only a replacement can restore previous pending orders.</summary>
        public bool Undo(Waypoint order, IReadOnlyList<Waypoint> replaced)
        {
            if (!CanUndo(order, replaced == null))
                return false;
            RemoveAt(queue.IndexOf(order));
            if (replaced != null)
                for (var i = 0; i < replaced.Count; i++)
                    Enqueue(replaced[i]);
            return true;
        }

        public void RemoveAt(int index)
        {
            if (index < 0 || index >= queue.Count)
                return;
            RepeatStops = false;
            queue.RemoveAt(index);
            if (index == 0)
                ClearRoute();
        }

        /// <summary>Explicit cancellation releases the hold only after dropping its work.</summary>
        public void CancelOrders()
        {
            ClearQueue();
            Paused = false;
            Status = Mode == EngineerMode.Off ? "Off" : "Orders canceled";
        }

        public void ClearQueue()
        {
            RepeatStops = false;
            queue.Clear();
            ClearRoute();
        }

        /// <summary>Forget the route so the next tick plans afresh (the network or the train changed).</summary>
        public void Replan()
        {
            route = null;
            planner = null;
            legIndex = 0;
            pieceHint = 0;
            lastPlanAttempt = double.NegativeInfinity;
            walkedAt = double.NegativeInfinity;
        }

        private void ClearRoute()
        {
            Replan();
            blockage = default;
            retryStop = default;
            retryExplanation = default;
            // Reset only when the head is discarded or replaced. A blocked
            // replan must retain its evidence until the next scan checks it.
            if (Mode == EngineerMode.Waypoints && !Paused)
                Status = queue.Count == 0 ? "Waiting for orders" : "Next order";
            aheadOwner = -1;
            aheadAt = double.NaN;
            aheadClosing = false;
            walk = null;
            walkPlanner = null;
            blockedSince = double.NaN;
            avoidOccupied = false;
            givingWayTo = -1;
            detour = null;
            ChosenSiding = null;
            waitingToPass = -1;
            passWaitSince = double.NaN;
            passCheckAt = double.NegativeInfinity;
            asideFor = -1;
            metWith = -1;
            metRoute = null;
            nowhereToGo = false;
            board?.Leave(owner, this);
            waitUntil = double.NaN;
            carsAtOrderStart = -1;
            coupledHere = false;
            expectedCarsAfterCut = null;
            actionIssued = false;
            couplingSince = double.NaN;
            planFailures = 0;
            airWarned = false;
            airChargePhase = 0;
            airProgressSince = double.NaN;
            airStallWarned = false;
            extraHoldHandbrakes = 0;
            cantMoveStatus = null;
            controller.Reset();
            controller.ForgetTries();
        }

        private double RequiredPipe(TrainState train) =>
            train.AmericanAir ? Settings.AmericanChargedPipe : Settings.ChargedPipe;

        /// <summary>Whether the train needs its pipe (or downhill auxiliary reservoirs) charged before departing.</summary>
        public bool NeedCharge(TrainState train, bool downhill = false) =>
            train.AirKnown && (train.CarPipeMin < RequiredPipe(train)
                || (downhill && train.AuxKnown && train.CarAuxMin < Settings.ChargedAuxDownhill));

        private static double LocoShare(TrainState train) => train.LocoMassShare > 0
            ? train.LocoMassShare
            : (double)Math.Max(1, train.PowerCars) / Math.Max(1, train.CarCount);

        private double IndependentHold(double locoShare) => Settings.LightBraking.Deceleration * 0.65 * locoShare;

        private static double RequiredHold(double grade) => grade * 9.81 * 1.5;

        // Even on dry rail a heavy train can roll back during the long
        // cylinder release. Use the same holding margin as for a descent.
        private bool NeedsUphillHold(TrainState train, double uphill) =>
            train.Controls.SlowAir && train.Controls.HasTrainBrake && (train.Steam || !train.Controls.ContinuousThrottle)
            && uphill >= Tuning.GradeStartFrom && train.HandbrakeCars > 0
            && (Adhesion(train) < Tuning.PoorRailAdhesion || IndependentHold(LocoShare(train)) < RequiredHold(uphill));

        // GripShare is the highest reading across engines, so it only
        // measures the whole pull directly on a single powered engine.
        private bool ProvePullBeforeRelease(TrainState train, double uphill, ConsistEnd? toward) =>
            train.HandbrakesOn > 0 && train.AirKnown && !NeedCharge(train) && CylindersReleased(train)
            && NeedsUphillHold(train, uphill) && train.PowerCars - train.TenderCars == 1
            && train.TrainMass > 0 && train.GripForce > 0
            // The grip reading is unsigned. Residual pull before the reverser
            // changes ends does not prove the engine can hold the new way.
            && (train.Steam ? toward.HasValue && train.Reverser == toward
                && train.SteamFeed > 1 && !double.IsNaN(train.SteamChest)
                : train.HasMotorCurrent && !Controls(train).PreferIndependent);

        private bool DepartureWait(TrainState train, double uphill, double speed) =>
            controller.DepartureWaiting || Math.Abs(speed) < StandingSpeed || train.HandbrakesOn > 0
            // A new downhill order can arrive during the last few cm/s of
            // a stop. Secure the cut before releasing depleted direct air.
            // Never confuse an in-motion service reduction with a restart.
            || (controller.FirstUpdate && train.Controls.SlowAir && uphill < -Tuning.GradeStartFrom
                && Math.Abs(speed) < Tuning.StandingBelow && NeedCharge(train, downhill: true))
            || (speed < 0 && speed > -Tuning.StandingBelow && NeedsUphillHold(train, uphill));

        private bool CylindersReleased(TrainState train) =>
            !train.AirKnown || train.CarCylinderMax < Settings.ReleasedCylinder
            || (lingerAccepted == train.CarCount && train.CarCylinderMax < Settings.LingeringCylinder);

        /// <summary>
        /// Freight-car hand brakes to hold a grade during recharge. Heavy or wet
        /// starts also need them until the car cylinders have released.
        /// </summary>
        public int NeededHoldHandbrakes(TrainState train, double uphill, bool downhill, int extra = 0)
        {
            if (!train.Controls.HasTrainBrake || !train.AirKnown || train.WagonCount <= 0)
                return 0;
            if (uphill >= controller.Tuning.GradeStartFrom)
                return NeedsUphillHold(train, uphill) && (NeedCharge(train) || !CylindersReleased(train))
                    ? train.HandbrakeCars : 0;
            var grade = Math.Abs(train.RiseTowardA);
            if (grade < controller.Tuning.GradeStartFrom)
                return 0;
            if (!NeedCharge(train, downhill))
                return 0;
            var available = train.HandbrakeCars > 0 ? train.HandbrakeCars : train.WagonCount;
            if (available <= 0)
                return 0;
            var needDecel = RequiredHold(grade);
            var locoShare = LocoShare(train);
            var indHold = IndependentHold(locoShare);
            if (indHold >= needDecel && extra <= 0)
                return 0;
            var perCar = 0.20 * Math.Max(0.1, 1.0 - locoShare) / Math.Max(1, available);
            var needed = indHold >= needDecel ? 0 : (int)Math.Ceiling((needDecel - indHold) / perCar);
            return Math.Min(available, Math.Max(0, needed) + Math.Max(0, extra));
        }

        // Charge-progress stall tracking and creep-escalation handbrake count for the current departure wait.
        private int airChargePhase;
        private double airProgressSince = double.NaN;
        private double airProgressBest;
        private bool airStallWarned;
        private int extraHoldHandbrakes;

        /// <summary>Whether every car's brakes are off and the train line (and downhill reservoirs, when known) charged: the train may take power.</summary>
        public bool AirReady(TrainState train, bool downhill = false)
        {
            if (!train.AirKnown)
                return true;
            return train.HandbrakesOn == 0
                && train.CarPipeMin >= RequiredPipe(train)
                && (!downhill || !train.AuxKnown || train.CarAuxMin >= Settings.ChargedAuxDownhill)
                && CylindersReleased(train);
        }

        // A brake that won't come off all the way, accepted for the train of this many cars (-1: none).
        private int lingerAccepted = -1;
        private double lingerSince = double.NaN;
        private double lingerLowest;

        /// <summary>What the engineer is waiting on while the brakes come off, for its status.</summary>
        private string AirStatus(TrainState train, bool downhill = false)
        {
            if (train.CarPipeMin < RequiredPipe(train))
                return $"Charging the train line: {Math.Max(0, train.CarPipeMin):F1} of {RequiredPipe(train):F1} bar";
            if (downhill && train.AuxKnown && train.CarAuxMin < Settings.ChargedAuxDownhill)
                return $"Charging the reservoirs: {Math.Max(0, train.CarAuxMin):F1} of {Settings.ChargedAuxDownhill:F1} bar";
            if (train.HandbrakesOn > 0 && CylindersReleased(train))
                return $"Taking off {train.HandbrakesOn} hand brake{(train.HandbrakesOn == 1 ? "" : "s")}";
            return $"Releasing the brakes: {train.CarCylinderMax:F1} bar in the cylinders";
        }

        // ---- Ticking ----

        public EngineerOutput Tick(double dt, TrainState train, IEngineerWorld world)
        {
            if (!Paused)
                clock += dt;
            // Coupling or splitting can change the train id before the route is cleared.
            if (owner != train.Owner)
                board?.Leave(owner, this);
            owner = train.Owner;
            var output = new EngineerOutput { Active = Mode != EngineerMode.Off };
            // A helper's controls are worked on the game side, from the lead engine.
            if (Mode == EngineerMode.Off || Mode == EngineerMode.Helper)
                return output;
            if (lastGraph != world.Graph)
            {
                lastGraph = world.Graph;
                if (Mode == EngineerMode.Road || (Mode == EngineerMode.Yard && walk != null && !walk.StillConnected(world.Graph)))
                {
                    // Never restart a measured yard move from its current position.
                    if (Mode == EngineerMode.Yard)
                        YardDistance = 0;
                    walk = null;
                    walkedAt = double.NegativeInfinity;
                }
                if (route == null)
                    lastPlanAttempt = double.NegativeInfinity;
                else if (!actionIssued && !coupledHere && !route.StillConnected(world.Graph, legIndex))
                    Replan();
            }
            if (!train.OnTrack)
            {
                if (Status != "Derailed or off the network")
                    Note = "Derailed or off the network";
                Explain(EngineerReason.OffTrack, "Derailed or off the network");
                output.Controls = Hold(train);
                ProtectIndependent(train, dt, ref output.Controls);
                return output;
            }
            if (Paused)
            {
                var moving = Math.Abs(train.SpeedTowardA) >= StandingSpeed;
                Explain(EngineerReason.RequestedHold, moving ? "Stopping to hold" : "Held by request");
                output.Controls = moving ? StopForHold(train, dt) : Hold(train, emergency: true);
                ProtectIndependent(train, dt, ref output.Controls);
                return output;
            }
            // Parked until the player releases it, a train may have its engine shut down.
            if (!train.CanMove && !(AwaitsRelease && Math.Abs(train.SpeedTowardA) < StandingSpeed))
            {
                Explain(EngineerReason.NoPower, train.Supply.Notice());
                output.Controls = Hold(train, longStand: AtLongWait(train));
                ProtectIndependent(train, dt, ref output.Controls);
                return output;
            }
            if (world.Occupancy.ScanIncomplete)
            {
                Explain(EngineerReason.PositionsUnknown, "Waiting for car positions");
                output.Controls = Hold(train, longStand: AtLongWait(train));
                ProtectIndependent(train, dt, ref output.Controls);
                return output;
            }
            switch (Mode)
            {
                case EngineerMode.Road:
                case EngineerMode.Yard:
                    TickWalk(dt, train, world, ref output);
                    break;
                case EngineerMode.Waypoints:
                    TickWaypoints(dt, train, world, ref output);
                    break;
            }
            if (train.Supply.Interrupted())
                output.Controls.Throttle = 0;
            if (output.Toward.HasValue)
                lastToward = output.Toward;
            if (controller.CantMove != CantMove.No && (Mode == EngineerMode.Road || Mode == EngineerMode.Yard || Mode == EngineerMode.Waypoints))
                GiveUp(train, ref output);
            // A slow-air train can creep below the wrong-way threshold
            // even under full service. Secure the cars after giving up,
            // including when the train only comes to a stand on a later tick.
            var failedUphill = cantMoveStatus != null && cantMoveReason == EngineerReason.Traction
                && !gaveUpUnderWay && gaveUpGrade >= Tuning.GradeStartFrom;
            var coolingOnGrade = controller.CoolingOnClimb && output.Toward.HasValue
                && (output.Toward == ConsistEnd.A ? train.RiseTowardA : -train.RiseTowardA) >= Tuning.GradeStartFrom;
            // Road zero can precede a departure on the same tick sequence.
            // Secure the standing cut before its air is released, including
            // when an external change has just taken the hand brakes off.
            var uphillRoadHold = Mode == EngineerMode.Road && RoadSpeed <= 0.01
                && NeedsUphillHold(train, Toward == ConsistEnd.A ? train.RiseTowardA : -train.RiseTowardA);
            if ((failedUphill || coolingOnGrade || uphillRoadHold) && train.Controls.SlowAir
                && Math.Abs(train.SpeedTowardA) < Tuning.StandingBelow && train.HandbrakesOn < train.HandbrakeCars)
            {
                output.ReleaseHandbrakes = false;
                output.SetHandbrakes = train.HandbrakeCars - train.HandbrakesOn;
            }
            ProtectIndependent(train, dt, ref output.Controls);
            return output;
        }

        private void ProtectIndependent(TrainState train, double dt, ref ControlOutput brakes)
        {
            if (!train.Controls.ManualLapLocoBrake || Math.Abs(train.SpeedTowardA) < Tuning.StandingBelow)
            {
                independentCeiling = 1;
                return;
            }

            // With the H-6 set, S-6 Running alone cannot vent the application. Bail the
            // engine while its wheels slide, leaving the cars' service reduction in place.
            if (train.LocoWheelSliding && (brakes.LocoBrake > 0 || brakes.TrainBrake > 0 || train.LocoBrakeCylinderShare > 0))
            {
                var applied = train.LocoBrakeCylinderShare > 0 ? train.LocoBrakeCylinderShare : brakes.LocoBrake;
                independentCeiling = Math.Min(independentCeiling, Math.Max(Tuning.SlideFloor, applied - Tuning.SlideInitialCut));
                brakes.Throttle = 0;
                brakes.LocoBrake = 0;
                brakes.BailOff = brakes.TrainBrake > 0.01;
                brakes.Sand = true;
            }
            else if (independentCeiling < 1)
            {
                independentCeiling = Math.Min(1, independentCeiling + Tuning.SlideRecovery * dt);
                brakes.LocoBrake = Math.Min(brakes.LocoBrake, independentCeiling);
            }
        }

        // ---- A train it can't move ----

        private CantMove gaveUp;
        private double gaveUpGrade;
        private bool gaveUpUnderWay;

        // What the engineer says it does, holding a train it gave up on, until its next order.
        private string cantMoveStatus;
        private EngineerReason cantMoveReason;

        /// <summary>
        /// A fair try made (the sand, the easing, the take-up, rests for the
        /// motors) and the train not moving, or not keeping moving: the
        /// orders end, and the train is held on its brakes until the next.
        /// </summary>
        private void GiveUp(TrainState train, ref EngineerOutput output, CantMove? cause = null)
        {
            gaveUp = cause ?? controller.CantMove;
            gaveUpUnderWay = controller.Progress > 50 && !controller.GuardedStart;
            var toward = output.Toward ?? lastToward ?? ConsistEnd.A;
            gaveUpGrade = toward == ConsistEnd.B ? -train.RiseTowardA : train.RiseTowardA;
            RepeatStops = false;
            queue.Clear();
            Mode = EngineerMode.Waypoints;
            ClearRoute();
            cantMoveStatus = gaveUpUnderWay ? "Can't keep the train moving here" : "Can't get the train moving here";
            Explain(cantMoveReason = EngineerReason.Traction, cantMoveStatus);
            output.Controls = Hold(train);
        }

        private void RefuseDescent(TrainState train, ref EngineerOutput output, CantMove cause)
        {
            gaveUp = cause;
            gaveUpUnderWay = false;
            gaveUpGrade = Math.Abs(train.RiseTowardA);
            RepeatStops = false;
            queue.Clear();
            Mode = EngineerMode.Waypoints;
            ClearRoute();
            cantMoveStatus = cause == CantMove.InsufficientBrakes
                ? "Full braking cannot hold this descent" : "Can't hold the train to charge here";
            Explain(cantMoveReason = EngineerReason.CannotHold, cantMoveStatus);
            output.Controls = Hold(train, emergency: true);
        }

        /// <summary>
        /// Once, the tick after the engineer gave up on moving its train:
        /// what held it back, the grade uphill the way it was going, and
        /// whether it had been under way.
        /// </summary>
        public bool TakeGiveUp(out CantMove cause, out double grade, out bool underWay)
        {
            cause = gaveUp;
            grade = gaveUpGrade;
            underWay = gaveUpUnderWay;
            if (gaveUp == CantMove.No)
                return false;
            gaveUp = CantMove.No;
            return true;
        }

        private void TickWaypoints(double dt, TrainState train, IEngineerWorld world, ref EngineerOutput output)
        {
            approachingCut = false;
            if (Holding != null)
            {
                Explain(HoldReason, Holding);
                // A long wait is held as firmly while something else holds the train too.
                output.Controls = Hold(train, longStand: AtLongWait(train));
                return;
            }
            if (queue.Count == 0)
            {
                if (cantMoveStatus == null)
                    Status = "Waiting for orders";
                else
                    Explain(cantMoveReason, cantMoveStatus);
                output.Controls = Hold(train);
                return;
            }
            // Renew even on the ticks spent standing clear or waiting for a replan.
            // An expired claim must not be reclaimed over a newer maneuver.
            if (ChosenSiding.HasValue)
            {
                var track = ChosenSiding.Value;
                if (world.Meets == null || world.Meets.SidingClaimed(track, this)
                    || world.Occupancy.IsOccupied(track, owner)
                    || !Refuge(world.Graph, track, train.Length))
                {
                    ClearRoute();
                    output.Controls = Hold(train);
                    Explain(EngineerReason.GivingWay, "Meet siding unavailable; replanning");
                    return;
                }
                Report(world, train, -1);
            }
            var wp = detour ?? queue[0];
            if (carsAtOrderStart < 0)
                carsAtOrderStart = train.CarCount;

            // Joining can move the far end beyond the route. Finish only the requested
            // coupling, before locating the new end. Other consist changes invalidate the route.
            if (wp.Action == WaypointAction.Couple && !wp.Here && !coupledHere && train.CarCount != carsAtOrderStart)
            {
                ClearRoute();
                output.Controls = Hold(train);
                Status = "Train changed; replanning pickup";
                return;
            }
            if (wp.Action == WaypointAction.Couple && !wp.Here && coupledHere)
            {
                output.Controls = Hold(train);
                couplingSince = double.NaN;
                if (Math.Abs(train.SpeedTowardA) < StandingSpeed)
                    ArriveAt(wp, train, ref output);
                else
                    Status = "Coupled";
                return;
            }

            // An order carried out where the train stands: no route, once it stands.
            if (wp.Here)
            {
                var wait = wp.WaitCondition;
                var atRest = Math.Abs(train.SpeedTowardA) < StandingSpeed;
                var waiting = atRest && wait != null && !wait.Ready(train, world);
                // Released, the brakes come off at once; until then a long wait is held as firmly as an
                // empty queue: the independent alone may not hold a grade.
                output.Controls = Hold(train, longStand: atRest && wait != null && wait.LongStand
                    && (waiting || wait.Kind == WaitKind.Duration));
                if (!atRest)
                    Status = wait != null ? "Stopping to wait" : "Stopping to cut off cars";
                else if (waiting)
                    Explain(wait.Impossible ? EngineerReason.WaitImpossible : EngineerReason.ScheduledWait, wait.Status);
                else
                    ArriveAt(wp, train, ref output);
                return;
            }

            // At the waypoint: carry out its action, wait, and move on.
            if (route != null && legIndex >= route.Legs.Count)
            {
                output.Controls = Hold(train);
                if (ReferenceEquals(wp, detour))
                    StoodAside(train);
                else
                    ArriveAt(wp, train, ref output);
                return;
            }

            // Stood aside for a train met face to face: not off again toward it until it has passed.
            if (route == null && waitingToPass >= 0 && clock < passCheckAt)
            {
                Explain(EngineerReason.GivingWay, "Stood aside; waiting for the other train to pass");
                output.Controls = Hold(train);
                return;
            }

            if (route == null)
            {
                var priorStop = blockage.Other.HasValue ? blockage : retryStop;
                retryStop = default;
                if (!Plan(wp, train, world))
                {
                    if (planFailures > 0 && lastPlanAttempt == clock)
                    {
                        if (detour != null)
                        {
                            // The place to step aside can't be reached any more: back to the order, and look again.
                            detour = null;
                            ChosenSiding = null;
                            if (givingWayTo < 0)
                                givingWayTo = asideFor;
                            // Still in that meet, and still the one to give way until the other takes over.
                            metWith = givingWayTo;
                            metGives = true;
                            asideFor = -1;
                            planFailures = 0;
                            lastPlanAttempt = double.NegativeInfinity;
                        }
                        else if (givingWayTo >= 0)
                        {
                            // Giving way, with no way round it: step aside, off its route, until it has passed.
                            nowhereToGo = !StepAside(train, world);
                        }
                    }
                    // Still in the meet with no route of its own: the other train may be the one that can move.
                    if (detour == null && givingWayTo >= 0)
                        Report(world, train, givingWayTo);
                    if (priorStop.Other.HasValue && (Reason == EngineerReason.NoRoute || Reason == EngineerReason.RouteFouled
                        || Reason == EngineerReason.WrongArrival))
                    {
                        blockage = priorStop;
                        if (ConfirmedBlocker(train, world).HasValue)
                            retryStop = blockage;
                        else
                            blockage = default;
                    }
                    output.Controls = Hold(train);
                    return;
                }
                givingWayTo = -1;
                // Stepping aside, its own way still stands behind it: the other train goes by it should the refuge be lost.
                if (detour == null)
                    metRoute = null;
                nowhereToGo = false;
                if (detour == null && waitingToPass >= 0 && StillToPass(world))
                {
                    Replan();
                    passCheckAt = clock + PassCheckInterval;
                    Explain(EngineerReason.GivingWay, "Stood aside; waiting for the other train to pass");
                    output.Controls = Hold(train);
                    return;
                }
                if (waitingToPass >= 0)
                    ChosenSiding = null;
                waitingToPass = -1;
            }

            var leg = route.Legs[legIndex];
            var leader = leg.Leader;
            var front = leader == ConsistEnd.A ? train.EndA : train.EndB;
            if (!leg.TryLocate(front, pieceHint, LocateTolerance, out var progress, out pieceHint))
            {
                var lastLegNow = legIndex == route.Legs.Count - 1;
                var past = leg.PastEnd(front);
                // On the last leg, a stop that ran a little long is still the stop: the order is
                // carried out where the train stands, not chased back for (there is no route to a
                // waypoint under the train). If still moving fast, use all brakes (including train
                // brake) so an independent-only cut doesn't coast off the end of the track.
                if (lastLegNow && past <= OvershootLimit)
                {
                    output.Controls = Hold(train, emergency: Math.Abs(train.SpeedTowardA) > 1.0);
                    if (Math.Abs(train.SpeedTowardA) < StandingSpeed)
                    {
                        legIndex = route.Legs.Count;
                        Note = $"stopped {past:F0} m past {wp.Label ?? "the waypoint"}";
                    }
                    Status = "Past the waypoint; stopping";
                    return;
                }
                // On a reversal leg, rolling a little past the reversal point along the lead still
                // clears the switch: stop cleanly first, then replan once from where we stand
                // rather than thrashing Replan + MovingTheWrongWay while still moving.
                if (!lastLegNow && leg.EndsInReversal && past <= OvershootLimit)
                {
                    output.Controls = Hold(train, emergency: Math.Abs(train.SpeedTowardA) > 2.5);
                    if (Math.Abs(train.SpeedTowardA) < StandingSpeed)
                    {
                        Replan();
                        Status = "Reversing";
                    }
                    else
                    {
                        Status = "Past the reversal; stopping";
                    }
                    return;
                }
                // Off the planned path: bring the train to a stand before replanning so we don't
                // replan mid-roll into MovingTheWrongWay every tick.
                output.Controls = Hold(train, emergency: Math.Abs(train.SpeedTowardA) > 1.0);
                if (Math.Abs(train.SpeedTowardA) < StandingSpeed)
                {
                    Status = "Off the route; replanning";
                    Replan();
                }
                else
                {
                    Status = "Off the route; stopping";
                }
                return;
            }
            var speed = leader == ConsistEnd.A ? train.SpeedTowardA : -train.SpeedTowardA;
            if (MovingTheWrongWay(leader, speed, train, ref output))
                return;
            var braking = Braking(train, leader);
            StoppingDistance = braking.DistanceToSlow(Math.Max(speed, 0), 0);
            var lastLeg = legIndex == route.Legs.Count - 1;
            var coupling = lastLeg && wp.Action == WaypointAction.Couple;
            var legEnd = lastLeg ? waypointAt : leg.Length;
            var cap = train.DrivetrainMaxSpeed > 0 ? Math.Min(Settings.MaxSpeed, train.DrivetrainMaxSpeed) : Settings.MaxSpeed;
            cap = Math.Min(cap, SnowDowngradeSpeed(Adhesion(train), Downhill(train, leader)));
            var stopAt = legEnd;
            var obstruction = EngineerReason.None;
            var reason = lastLeg ? "waypoint" : "reversal";
            var lookahead = Math.Max(300, braking.DistanceToSlow(Math.Max(speed, cap), 0) + 150);
            // Switches are set only as the train needs them: within its braking distance and a margin.
            var switchReach = Math.Max(SwitchReachMin, braking.DistanceToSlow(Math.Max(speed, 0), 0) + SwitchReachMargin);

            // Met face to face and not giving way: stand while the train giving way still has a way to
            // run over this one's (backing off along it, or pulling up ahead to turn off it), holding no
            // switch it may want.
            var letThrough = metWith >= 0 && !metGives && GivingWayAhead(world);

            // Keep the exit and everything beyond it free for the oncoming
            // crew. Physical obstructions closer than this stop still win.
            var opposing = -1;
            if (!letThrough && !OnMeetDetour && world.Meets?.HasOther(owner) == true)
            {
                for (var i = 0; i < leg.Switches.Count; i++)
                {
                    var exit = leg.Switches[i];
                    if (exit.AtDistance <= progress)
                        continue;
                    if (exit.AtDistance > progress + lookahead || exit.AtDistance - AsideClear >= stopAt)
                        break;
                    var before = leg.Pieces[leg.PieceIndexAt(exit.AtDistance - 0.01)];
                    if (before.Track == world.Graph.Junction(exit.Junction).StemTrack)
                        continue;
                    opposing = world.Meets.Opponent(world.Graph, exit, this, owner, train.Length);
                    if (opposing < 0)
                        continue;
                    stopAt = exit.AtDistance - AsideClear;
                    switchReach = Math.Min(switchReach, stopAt - progress);
                    obstruction = EngineerReason.GivingWay;
                    reason = "an opposing train on the single line";
                    break;
                }
            }

            // Switches ahead: set them, or stop short of one that can't be.
            var waitingForSwitch = false;
            SwitchSetting? blockedSwitch = null;
            var foulingReach = 0.0;
            var legSwitches = leg.Switches;
            for (var i = 0; i < legSwitches.Count && !letThrough; i++)
            {
                var sw = legSwitches[i];
                if (sw.AtDistance <= progress || sw.AtDistance > progress + switchReach)
                    continue;
                // A leg that passes a switch twice (round a loop) wants it one way and then the
                // other: only the nearer pass is set, until the leading end has made it.
                if (WantedSooner(legSwitches, i, progress))
                    continue;
                if (world.SelectedBranch(sw.Junction) == sw.Branch)
                {
                    world.Reserve(sw.Junction, owner);
                    continue;
                }
                // Never under the train itself or with the leading end all but on the points:
                // the cars' places are half a second old, and round a loop the tail may still be on it.
                if (sw.AtDistance > progress + 1 && world.CanThrow(sw.Junction, owner) && !world.PointsOccupied(sw.Junction))
                {
                    world.Throw(sw.Junction, sw.Branch, owner);
                    continue;
                }
                var before = sw.AtDistance - Settings.SwitchStandoff;
                if (before < stopAt)
                {
                    stopAt = before;
                    reason = "a switch that can't be set";
                    obstruction = EngineerReason.SwitchBlocked;
                    waitingForSwitch = true;
                    blockedSwitch = sw;
                }
                break;
            }

            // Cars ahead: stop short of them, unless they're the cut to couple to.
            var range = coupling ? Math.Max(lookahead, leg.Length - progress + 1) : lookahead;
            var obstacle = world.Occupancy.FirstAhead(leg, progress, pieceHint, range, owner, out var obstacleOwner);
            var target = coupling && !double.IsPositiveInfinity(obstacle) && obstacle >= waypointAt - CoupleReachBack
                && !world.Occupancy.IsMoving(obstacleOwner)
                && (!wp.PickupOwner.HasValue || wp.PickupOwner.Value == obstacleOwner);
            if (letThrough)
            {
                stopAt = Math.Min(stopAt, progress);
                reason = "a train giving way";
                obstruction = EngineerReason.GivingWay;
            }

            // Another train coming this way: it brakes too (or should), and each takes half the gap.
            var oncoming = Oncoming(obstacle, obstacleOwner);
            if (!target && oncoming)
                obstacle = progress + (obstacle - progress) / 2;
            if (!target && obstacle - Settings.CarGap < stopAt)
            {
                stopAt = obstacle - Settings.CarGap;
                reason = "cars ahead";
                obstruction = EngineerReason.CarsAhead;
            }
            var fouledStop = FouledSwitchAhead(leg, progress, lookahead, world, out var fouled, out var foulReach);
            if (fouledStop < stopAt)
            {
                stopAt = fouledStop;
                reason = "cars fouling a switch";
                obstruction = EngineerReason.SwitchBlocked;
                blockedSwitch = fouled;
                foulingReach = foulReach;
                if (target && fouled.AtDistance < obstacle)
                    target = false;
            }

            Progress = progress;
            output.Toward = leader;
            if (target && (waitingForSwitch || opposing >= 0) && stopAt < obstacle)
            {
                // A switch it can't set comes first: wait there before running in to couple.
                target = false;
            }
            if (target)
            {
                TickCoupling(dt, train, wp, speed, progress, obstacle, obstacleOwner, cap, braking, ref output);
                return;
            }

            // A switchback's mark includes spare room beyond the points. If the train
            // has almost stopped already, avoid a second start just to use up the margin.
            var pulledClear = false;
            var tailFouls = false;
            if (!lastLeg && leg.EndsInReversal && obstruction == EngineerReason.None
                && legEnd - progress <= Conductor.ReversalWindow && Math.Abs(speed) < 0.15)
            {
                var back = route.Legs[legIndex + 1];
                var tail = back.Leader == ConsistEnd.A ? train.EndA : train.EndB;
                var outward = back.Leader == ConsistEnd.A ? train.OutwardA : train.OutwardB;
                pulledClear = ClearToReverse(back, tail, outward, world, out tailFouls);
                if (pulledClear)
                    stopAt = Math.Min(stopAt, progress);
            }
            StopAt = stopAt;
            // On direct-release air the train may reach a steep stop before
            // it has held a steady brake long enough to measure the grade.
            var steepStop = train.AmericanAir && train.Controls.SlowAir && !IndependentOnly(train)
                && stopAt - progress <= 550 && StopDescent(world.Graph, leg, stopAt, train.Length) >= 0.015;
            if (steepStop)
            {
                braking = new BrakingModel(Math.Min(braking.Deceleration, 0.022), braking.Delay);
                StoppingDistance = braking.DistanceToSlow(Math.Max(speed, 0), 0);
                cap = Math.Min(cap, braking.SpeedToMeet(2.2, Math.Max(0, stopAt - progress - 400)));
            }
            TargetSpeed = planner.TargetSpeed(progress, cap, stopAt, braking);
            var uphill = output.Toward == ConsistEnd.B ? -train.RiseTowardA : train.RiseTowardA;
            var downhill = uphill < -controller.Tuning.GradeStartFrom;
            var needHoldHb = NeededHoldHandbrakes(train, uphill, downhill, extraHoldHandbrakes);
            var willWait = DepartureWait(train, uphill, speed);
            var holdForHandbrakes = willWait && !AirReady(train, downhill) && needHoldHb > 0 && train.HandbrakesOn < needHoldHb;
            var availableHb = train.HandbrakeCars > 0 ? train.HandbrakeCars : train.WagonCount;
            var pipeEmptyForBrake = train.AirKnown && train.CarPipeMin < 1.5 && availableHb > 0 && train.HandbrakesOn >= availableHb;
            output.Controls = controller.Update(new ControlInput
            {
                SteepStop = steepStop,
                EmptyAmericanCylinders = train.AmericanAir && train.AirKnown && train.AuxKnown
                    && train.CarCylinderMax < Settings.ReleasedCylinder && train.CarAuxMin < Settings.ChargedAuxDownhill,
                CanResetMixedAir = train.AuxKnown && train.CarAuxMin >= Settings.ChargedAuxDownhill
                    && train.CarCylinderMax > Settings.ReleasedCylinder,
                Speed = speed,
                Target = TargetSpeed,
                TargetAhead = planner.TargetSpeed(progress + Math.Max(0, speed) * braking.Delay, cap, stopAt, braking),
                HasTargetAhead = true,
                ToStop = stopAt - progress,
                Dt = dt,
                BrakesDragging = !AirReady(train, downhill),
                CarBrakesApplied = !CylindersReleased(train),
                HandbrakesOn = train.HandbrakesOn > 0,
                ProvePull = ProvePullBeforeRelease(train, uphill, output.Toward),
                HoldForHandbrakes = holdForHandbrakes,
                PipeEmptyForBrake = pipeEmptyForBrake,
                Slipping = train.Slipping,
                SlipLevel = train.SlipLevel,
                MotorHeat = train.MotorHeat,
                Uphill = uphill,
                AmpsShare = train.MotorAmpsShare,
                MotorCurrentKnown = train.HasMotorCurrent,
                GripShare = train.GripShare,
                ChestKnown = train.Steam && train.SteamFeed > 1 && !double.IsNaN(train.SteamChest),
                ChestPressure = train.SteamChest,
                FeedPressure = train.SteamFeed,
                TrainMass = train.TrainMass,
                GripForce = train.GripForce,
                FinalDeceleration = FinalDecelerationFor(train, braking),
                UnsandedGripShare = train.UnsandedGripShare,
                PowerCut = train.PowerCut,
                LocoMassShare = train.LocoMassShare,
                LocoBrakeCylinderShare = train.LocoBrakeCylinderShare,
                CarCount = train.CarCount,
                RailAdhesion = train.RailAdhesion,
                SandLevel = train.SandLevel,
                WheelSliding = train.WheelSliding,
                WheelSlideLevel = train.WheelSlideLevel,
                LocoWheelSliding = train.LocoWheelSliding,
            }, Controls(train));
            if (WaitForAir(train, uphill, holdForHandbrakes ? needHoldHb : 0, ref output))
                return;

            var stopped = Math.Abs(speed) < 0.05;
            var atStop = stopAt - progress <= Math.Max(2, controller.Tuning.FinalStopDistance + 0.5);
            // Below 0.1 m/s stock rolling brake force fades. At the mark,
            // put on the freight handbrakes needed for the next recharge
            // while the train brake is still fully applied.
            if (atStop && uphill <= -0.022 && train.Controls.SlowAir && !stopped
                && Math.Abs(speed) < Tuning.StandingBelow && output.Controls.TrainBrake >= 0.99
                && output.Controls.Throttle <= 0 && !train.WheelSliding && !train.Slipping
                && needHoldHb > train.HandbrakesOn)
                output.SetHandbrakes = needHoldHb - train.HandbrakesOn;
            // Cars standing on the waypoint, or just past it: alongside them is as near as it gets.
            var carsAtWaypoint = lastLeg && !coupling && obstruction == EngineerReason.CarsAhead && !world.Occupancy.IsMoving(obstacleOwner)
                && (obstacle >= legEnd - 1 || world.Occupancy.IsOccupiedBy(wp.Position.Track, wp.Position.Offset - 1, wp.Position.Offset + 1, obstacleOwner));
            if (stopped && atStop && (pulledClear || stopAt >= legEnd - 0.01 || carsAtWaypoint))
            {
                // With the slack stretched out the tail can still be on the old
                // branch at the nominal mark. Plan the rest of the pull from here.
                if (tailFouls)
                {
                    output.Controls = Hold(train);
                    Replan();
                    Status = "Replanning to pull clear";
                    return;
                }
                blockedSince = double.NaN;
                legIndex++;
                pieceHint = 0;
                controller.Reset();
                if (legIndex < route.Legs.Count)
                {
                    var next = route.Legs[legIndex];
                    Progress = next.StartOverlap;
                    planner = BuildPlanner(world.Graph, next, train.Length);
                    AddLimitsUnderTrain(planner, world, next.Leader == ConsistEnd.A ? train.EndA : train.EndB,
                        next.Leader == ConsistEnd.A ? train.OutwardA : train.OutwardB, train.Length);
                    Status = "Reversing";
                }
                else
                {
                    Status = coupling ? "No cars to couple to at " + (wp.Label ?? "the waypoint") : "At " + (wp.Label ?? "waypoint");
                    if (coupling)
                    {
                        wp.Outcome = OrderOutcome.NoCars;
                        Note = "found no cars to couple to at " + (wp.Label ?? "the waypoint");
                    }
                }
                return;
            }

            if (stopped && atStop && letThrough)
            {
                Explain(EngineerReason.GivingWay, "Waiting for the train giving way to clear the line");
                if (!target && obstacleOwner == metWith && obstacle - progress <= Settings.CarGap + 2)
                    RecordStop(null);
                // Still held up by it, as it sees: it goes on giving way.
                Report(world, train, metWith);
                return;
            }
            if (stopped && atStop)
            {
                if (double.IsNaN(blockedSince))
                    blockedSince = clock;
                Explain(obstruction, "Waiting: " + reason);
                // Held at a switch counts too, by the train that keeps it from being set: two trains can
                // meet at the points, one of them held there and the other by its cars.
                var heldBy = obstruction == EngineerReason.GivingWay ? opposing
                    : obstruction == EngineerReason.CarsAhead ? obstacleOwner
                    : obstruction == EngineerReason.SwitchBlocked ? BlockerAt(StopHere(blockedSwitch), world) ?? -1 : -1;
                Report(world, train, heldBy);
                // Another engineer's train, held up by this one: met face to face on one line. One gives
                // way, looking for a way round or a place to step aside; the other waits for it, and
                // looks for a way itself only if that comes to nothing.
                var after = Settings.BlockedReplanAfter;
                if (heldBy >= 0 && board != null && board.TryGet(heldBy, out var other, out var otherWaitsOn, out var otherLength)
                    && !ReferenceEquals(other, this) && otherWaitsOn == owner)
                {
                    if (metWith != heldBy)
                    {
                        // If one crew has decided, the other takes the complementary role.
                        // A tablet press between ticks must never make both crews back up.
                        metGives = other.metWith == owner ? !other.metGives
                            : MeetBoard.Gives(train.Length, owner, MeetPreference, otherLength, heldBy, other.MeetPreference);
                        metWith = heldBy;
                    }
                    // The one giving way has nowhere to go: this one tries instead.
                    if (!metGives && other.nowhereToGo && other.givingWayTo == owner)
                    {
                        metGives = true;
                        // Told at once, whatever holds it just then: it now waits for this one, and doesn't
                        // follow it as it backs off, even once it finds a way again.
                        if (other.metWith == owner)
                            other.metGives = false;
                    }
                }
                if (heldBy >= 0 && heldBy == metWith)
                {
                    // Still the train met, though it no longer waits (it's off to give way): the same rule.
                    Status = metGives ? "Waiting: a train coming the other way; giving way" : "Waiting: a train coming the other way";
                    Reason = EngineerReason.GivingWay;
                    if (!metGives)
                        after *= Settings.MeetHoldFactor;
                }
                else
                {
                    heldBy = -1;
                }
                // A switch wait that isn't mutual stays out of the meet: it must not trigger a reversal.
                if (obstruction == EngineerReason.CarsAhead || obstruction == EngineerReason.SwitchBlocked)
                    RecordStop(obstruction == EngineerReason.SwitchBlocked ? blockedSwitch : null);
                if (obstruction == EngineerReason.GivingWay && heldBy < 0)
                    return;
                if (clock - blockedSince > after)
                {
                    // Look for a way round whatever stands in the way.
                    blockedSince = double.NaN;
                    avoidOccupied = true;
                    givingWayTo = heldBy;
                    // On the way to a refuge, the way it wants is still the one it met the other train on.
                    if (heldBy >= 0 && (detour == null || metRoute == null))
                    {
                        metRoute = route;
                        metLeg = legIndex;
                        metPiece = pieceHint;
                    }
                    // A hold or partial scan can intervene before the first retry.
                    retryStop = blockage;
                    Replan();
                }
                return;
            }
            blockedSince = double.NaN;
            if (!letThrough)
                metWith = -1;
            Report(world, train, -1);
            if (waitingForSwitch || obstruction == EngineerReason.GivingWay)
                Status = "Stopping: " + reason;
            else
                SayRunning(wp, legIndex + 1, route.Legs.Count);

            Blockage StopHere(SwitchSetting? points) => new Blockage
            {
                Owner = owner, Graph = world.Graph, Front = front, Leg = leg, Piece = pieceHint,
                Progress = progress, Range = Settings.CarGap + Math.Max(2, controller.Tuning.FinalStopDistance + 0.5),
                Switch = points, FoulingReach = foulingReach,
            };

            void RecordStop(SwitchSetting? points)
            {
                blockage = StopHere(points);
                blockage.Other = BlockerAt(blockage, world);
            }
        }

        private bool ClearToReverse(RouteLeg back, TrackPosition tail, TrackDirection outward, IEngineerWorld world, out bool tailFouls)
        {
            tailFouls = !back.TryLocate(tail, 0, 0, out var at, out var piece);
            if (tailFouls)
                return false;
            // Only shorten a pull onto the common stem. A coupler on either branch
            // may still foul the other even when it is well past the switch blades.
            for (var i = 0; i < back.Switches.Count; i++)
            {
                var sw = back.Switches[i];
                if (sw.AtDistance <= back.StartOverlap)
                    continue;
                if (sw.AtDistance - back.StartOverlap > Conductor.ReversalWindow + 0.01)
                    return false;
                var junction = world.Graph.Junction(sw.Junction);
                if (tail.Track != junction.StemTrack || outward.ExitEnd() != junction.StemEnd
                    || back.Pieces[piece].Direction != outward || world.SelectedBranch(sw.Junction) == sw.Branch)
                    return false;
                var gap = Math.Min(sw.AtDistance - at, Math.Abs(tail.Offset - world.Graph.OffsetOf(tail.Track, junction.StemEnd)));
                tailFouls = gap <= Interlocking.FoulingDistance;
                return gap >= Interlocking.FoulingDistance + 1
                    && world.CanThrow(sw.Junction, owner) && !world.PointsOccupied(sw.Junction)
                    && !Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, sw.Junction, sw.Branch, owner);
            }
            return false;
        }

        /// <summary>
        /// The run in to a coupling: the braking curve down to coupling
        /// speed at the cars, then on at that speed until the couplers meet,
        /// asking the game side to couple once they're in reach.
        /// </summary>
        private void TickCoupling(double dt, TrainState train, Waypoint wp, double speed, double progress, double obstacle,
            int obstacleOwner, double cap, BrakingModel braking, ref EngineerOutput output)
        {
            var gap = obstacle - progress;
            approachingCut = true;
            StopAt = obstacle;
            // Down the braking curve to a fast walk for the run in, and to coupling speed a few
            // meters short of the cars; then on at that speed into them, held closely to it.
            // Settle early below the rescue cutoff, leaving room for the
            // controller's close-work tolerance and a small grade.
            var slowest = Math.Min(Settings.CouplingSpeed, wp.RescueApproach ? Math.Min(0.45, cap) : cap);
            var settle = wp.RescueApproach ? 12 : CoupleSettle;
            var runIn = Math.Max(slowest, Math.Min(Settings.CouplingRunInSpeed, Math.Min(Settings.YardSpeed, cap)));
            double Approach(double at, double gapThen)
            {
                var v = planner.TargetSpeed(at, cap, double.PositiveInfinity, braking);
                v = Math.Min(v, braking.SpeedToMeet(runIn, gapThen - CoupleRunIn));
                v = Math.Min(v, braking.SpeedToMeet(slowest, gapThen - settle));
                return Math.Max(v, slowest);
            }
            TargetSpeed = Approach(progress, gap);
            var reach = Math.Max(0, speed) * braking.Delay;
            var uphill = output.Toward == ConsistEnd.B ? -train.RiseTowardA : train.RiseTowardA;
            var downhill = uphill < -controller.Tuning.GradeStartFrom;
            var needHoldHb = NeededHoldHandbrakes(train, uphill, downhill, extraHoldHandbrakes);
            var willWait = DepartureWait(train, uphill, speed);
            var holdForHandbrakes = willWait && !AirReady(train, downhill) && needHoldHb > 0 && train.HandbrakesOn < needHoldHb;
            var availableHb = train.HandbrakeCars > 0 ? train.HandbrakeCars : train.WagonCount;
            var pipeEmptyForBrake = train.AirKnown && train.CarPipeMin < 1.5 && availableHb > 0 && train.HandbrakesOn >= availableHb;
            output.Controls = gap <= 0.15
                ? Hold(train)
                : controller.Update(new ControlInput
                {
                    Speed = speed,
                    Target = TargetSpeed,
                    TargetAhead = Approach(progress + reach, gap - reach),
                    HasTargetAhead = true,
                    ToStop = double.PositiveInfinity,
                    Tight = gap <= CoupleRunIn + reach,
                    Dt = dt,
                    BrakesDragging = !AirReady(train, downhill),
                    CarBrakesApplied = !CylindersReleased(train),
                    HandbrakesOn = train.HandbrakesOn > 0,
                    ProvePull = ProvePullBeforeRelease(train, uphill, output.Toward),
                    HoldForHandbrakes = holdForHandbrakes,
                    PipeEmptyForBrake = pipeEmptyForBrake,
                    Slipping = train.Slipping,
                    SlipLevel = train.SlipLevel,
                    MotorHeat = train.MotorHeat,
                    Uphill = uphill,
                    AmpsShare = train.MotorAmpsShare,
                MotorCurrentKnown = train.HasMotorCurrent,
                    GripShare = train.GripShare,
                    ChestKnown = train.Steam && train.SteamFeed > 1 && !double.IsNaN(train.SteamChest),
                    ChestPressure = train.SteamChest,
                    FeedPressure = train.SteamFeed,
                    TrainMass = train.TrainMass,
                    GripForce = train.GripForce,
                    UnsandedGripShare = train.UnsandedGripShare,
                    PowerCut = train.PowerCut,
                    LocoMassShare = train.LocoMassShare,
                    LocoBrakeCylinderShare = train.LocoBrakeCylinderShare,
                    CarCount = train.CarCount,
                    RailAdhesion = train.RailAdhesion,
                SandLevel = train.SandLevel,
                    WheelSliding = train.WheelSliding,
                    WheelSlideLevel = train.WheelSlideLevel,
                    LocoWheelSliding = train.LocoWheelSliding,
                }, Controls(train));
            if (WaitForAir(train, uphill, holdForHandbrakes ? needHoldHb : 0, ref output))
            {
                // Held for its brakes within reach of the cars (it has just coupled a cold cut,
                // and the next stands a metre on): it isn't trying yet, so the time doesn't count.
                // In game, 2026-11-10, a coupling was given up while the train line charged.
                couplingSince = double.NaN;
                return;
            }
            if (gap > CoupleReach)
            {
                couplingSince = double.NaN;
            }
            else
            {
                output.CoupleAt = output.Toward;
                output.CoupleOwner = obstacleOwner;
                if (double.IsNaN(couplingSince))
                    couplingSince = clock;
                if (clock - couplingSince > CouplingTimeout)
                {
                    // It won't take: say so and go on with the queue.
                    legIndex = route.Legs.Count;
                    couplingSince = double.NaN;
                    Status = "Couldn't couple at " + (wp.Label ?? "the waypoint");
                    Reason = EngineerReason.CouplingFailed;
                    output.CoupleAt = null;
                    wp.Outcome = OrderOutcome.NotCoupled;
                    Note = "couldn't couple at " + (wp.Label ?? "the waypoint") + ": the couplers met and wouldn't take";
                    output.Controls = Hold(train);
                    return;
                }
            }
            if (gap <= CoupleReach)
                Status = "Coupling";
            else
                Say(StatusKind.RunningIn, (int)Math.Round(gap));
        }

        private void ArriveAt(Waypoint wp, TrainState train, ref EngineerOutput output)
        {
            if (wp.Action == WaypointAction.Couple && !coupledHere && wp.Outcome == OrderOutcome.None)
            {
                // Running past the end of the search is a stop, never proof of contact.
                wp.Outcome = OrderOutcome.NotCoupled;
                Note = "couldn't confirm coupling at " + (wp.Label ?? "the waypoint");
            }
            if (coupledHere && wp.Action == WaypointAction.Couple && (wp.CutAfterCoupling != null || wp.KeepCars.HasValue) && !actionIssued && carsAtOrderStart >= 0)
            {
                // Coupled to more than the order wants: cut the rest off again where they stand.
                var coupled = train.CarCount - carsAtOrderStart;
                var extra = wp.CutAfterCoupling != null ? wp.CutAfterCoupling() : coupled - wp.KeepCars.Value;
                extra = Math.Min(extra, train.WagonCount);
                actionIssued = true;
                if (coupled > 0 && extra > 0)
                {
                    expectedCarsAfterCut = train.CarCount - extra;
                    output.Cut = new CutRequest(extra, setHandbrakes: true);
                    waitUntil = clock + Math.Max(2, wp.WaitSeconds);
                    Status = $"Leaving the {extra} car{(extra == 1 ? "" : "s")} it doesn't need";
                    return;
                }
            }
            if (wp.Action == WaypointAction.Uncouple && !actionIssued)
            {
                var cars = Math.Min(wp.CutCount != null ? wp.CutCount() : wp.CarCount, train.WagonCount);
                actionIssued = true;
                if (cars <= 0)
                {
                    // Nothing to cut: not done, and not to be reported as done.
                    wp.Outcome = OrderOutcome.NothingCut;
                    Note = "had no cars to leave at " + (wp.Label ?? "the waypoint");
                    queue.RemoveAt(0);
                    ClearRoute();
                    return;
                }
                expectedCarsAfterCut = train.CarCount - cars;
                output.Cut = new CutRequest(cars, wp.SetHandbrakes);
                waitUntil = clock + Math.Max(2, wp.WaitSeconds);
                Status = $"Cutting off {cars} car{(cars == 1 ? "" : "s")}";
                return;
            }
            if (double.IsNaN(waitUntil))
                waitUntil = clock + wp.WaitSeconds;
            if (clock < waitUntil)
            {
                if (wp.WaitSeconds > 0)
                    Explain(EngineerReason.ScheduledWait, wp.WaitCondition != null
                        ? $"Waiting {waitUntil - clock:F0} s"
                        : $"At {wp.Label ?? "waypoint"}; waiting {waitUntil - clock:F0} s");
                return;
            }
            if (expectedCarsAfterCut.HasValue && train.CarCount != expectedCarsAfterCut.Value)
            {
                wp.Outcome = OrderOutcome.NothingCut;
                Note = "couldn't confirm the cut at " + (wp.Label ?? "the waypoint");
            }
            // Done with this order (a coupling that found nothing has said so already).
            if (wp.Outcome == OrderOutcome.None)
            {
                wp.Outcome = OrderOutcome.Done;
                if (wp.DoneNote != null)
                    Note = wp.DoneNote;
            }
            queue.RemoveAt(0);
            if (RepeatStops && wp.Outcome == OrderOutcome.Done)
            {
                wp.Outcome = OrderOutcome.None;
                wp.ArrivalMet = true;
                queue.Add(wp);
            }
            else
                RepeatStops = false;
            ClearRoute();
        }

        // ---- Two trains met face to face ----

        // The first car ahead as last seen moving along the leg: whose, where, when, and whether it was closing in.
        private int aheadOwner = -1;
        private int aheadLeg = -1;
        private double aheadAt = double.NaN;
        private double aheadSince;
        private bool aheadClosing;

        /// <summary>Closing faster than this, m/s, the train ahead is coming this way.</summary>
        public const double OncomingSpeed = 0.3;

        /// <summary>
        /// Whether the first car ahead is another train's coming this way:
        /// its near end moving back along the leg, as the scans of the cars
        /// (twice a second) show it, the same train on the same leg.
        /// </summary>
        private bool Oncoming(double obstacle, int obstacleOwner)
        {
            if (double.IsPositiveInfinity(obstacle) || obstacleOwner != aheadOwner || legIndex != aheadLeg || double.IsNaN(aheadAt))
            {
                aheadOwner = obstacleOwner;
                aheadLeg = legIndex;
                aheadAt = obstacle;
                aheadSince = clock;
                aheadClosing = false;
                return false;
            }
            if (Math.Abs(obstacle - aheadAt) > 0.01)
            {
                var elapsed = clock - aheadSince;
                aheadClosing = elapsed > 0 && (aheadAt - obstacle) / elapsed > OncomingSpeed;
                aheadAt = obstacle;
                aheadSince = clock;
            }
            else if (clock - aheadSince > 1.5)
            {
                // Unchanged over three scans: it has stopped.
                aheadClosing = false;
            }
            return aheadClosing;
        }

        private void Report(IEngineerWorld world, TrainState train, int waitingOn)
        {
            board = world.Meets;
            board?.Report(owner, this, waitingOn, train.Length);
        }

        /// <summary>
        /// Giving way to a train met face to face, with no way round it:
        /// onto the nearest clear track off that train's route that holds
        /// this one whole, there to wait until it has passed. Tracks are
        /// tried nearest first, by the network, a few at most.
        /// </summary>
        private bool StepAside(TrainState train, IEngineerWorld world)
        {
            // Not while the other is already stepping aside for this one: one moves, the other stays.
            if (board == null || !board.TryGet(givingWayTo, out var other, out _, out _) || other.WayAhead(out _, out _) == null
                || other.StepsAsideFor(owner))
                return false;
            var graph = world.Graph;
            var seen = new HashSet<int>();
            var frontier = new SortedSet<(double Distance, int Track)>();
            foreach (var start in new[] { train.EndA.Track, train.EndB.Track })
            {
                if (seen.Add(start))
                    frontier.Add((0, start));
            }
            var tries = 0;
            while (frontier.Count > 0 && tries < StepAsideTries)
            {
                var (distance, track) = frontier.Min;
                frontier.Remove(frontier.Min);
                var reach = distance + graph.Length(track);
                if (reach <= Settings.StepAsideReach)
                {
                    foreach (var end in new[] { TrackEnd.Start, TrackEnd.End })
                    {
                        foreach (var link in graph.Links(track, end))
                        {
                            if (seen.Add(link.Track))
                                frontier.Add((reach, link.Track));
                        }
                    }
                }
                if (other.UsesAhead(track) || !CanStepAside(world, track, train.Length, owner))
                    continue;
                tries++;
                var aside = AsideOn(graph, track, train.Length);
                var plan = RoutePlanner.Plan(aside, train, world, null, avoidOccupied: true);
                if (plan.Route == null)
                    continue;
                ChosenSiding = track;
                Report(world, train, -1);
                detour = aside;
                asideFor = givingWayTo;
                givingWayTo = -1;
                planFailures = 0;
                lastPlanAttempt = double.NegativeInfinity;
                Status = "Stepping aside for a train coming the other way";
                Note = "stepping aside onto a clear track for a train coming the other way";
                return true;
            }
            return false;
        }

        /// <summary>How far onto a track stepped aside onto the whole train stands, from each end with a switch, m: clear of the switch's fouling reach.</summary>
        public const double AsideClear = Fouling.Reach + 5;

        /// <summary>Do not pick a refuge whose far turnout is already fouled.
        /// The route planner only sees turnouts actually crossed on the way in.</summary>
        public static bool CanStepAside(IEngineerWorld world, int track, double length, int owner)
        {
            var graph = world.Graph;
            if (world.Occupancy.ScanIncomplete || !Refuge(graph, track, length)
                || world.Occupancy.IsOccupied(track, int.MinValue) || world.Meets?.SidingClaimed(track) == true)
                return false;
            return EndsClear(world, track, TrackEnd.Start, owner) && EndsClear(world, track, TrackEnd.End, owner);
        }

        private static bool EndsClear(IEngineerWorld world, int track, TrackEnd end, int owner)
        {
            // Stock turnout legs often join the siding by a plain joint several
            // metres from the points. Follow the rail up to the fouling limit.
            var graph = world.Graph;
            var remaining = Fouling.Reach;
            var links = graph.Links(track, end);
            for (var hops = 0; links.Length == 1 && !links[0].NeedsJunction; hops++)
            {
                var leg = links[0];
                remaining -= graph.Length(leg.Track);
                if (remaining < 0 || hops >= graph.TrackCount)
                    return true;
                links = graph.Links(leg.Track, leg.End.Other());
            }
            foreach (var link in links)
            {
                if (link.NeedsJunction && (world.Jammed(link.Junction, owner)
                    || Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, link.Junction, link.Branch, owner)))
                    return false;
            }
            return true;
        }

        /// <summary>Whether a track holds a train of <paramref name="trainLength"/> whole, clear of the switches at its ends.</summary>
        private static bool Refuge(TrackGraph graph, int track, double trainLength)
        {
            var start = graph.Links(track, TrackEnd.Start).Length > 0;
            var end = graph.Links(track, TrackEnd.End).Length > 0;
            if (!start && !end)
                return false;
            var need = trainLength + AsideClear + (start && end ? AsideClear : OrderGoals.BufferMargin);
            return graph.Length(track) >= need;
        }

        /// <summary>Onto a track stepped aside onto, by either end with a way in: the rear end <see cref="AsideClear"/> in from it.</summary>
        private static Waypoint AsideOn(TrackGraph graph, int track, double trainLength)
        {
            var goals = new List<WaypointGoal>();
            var length = graph.Length(track);
            foreach (var entry in new[] { TrackEnd.Start, TrackEnd.End })
            {
                if (graph.Links(track, entry).Length == 0)
                    continue;
                var along = trainLength + AsideClear;
                goals.Add(new WaypointGoal(new TrackPosition(track, entry == TrackEnd.Start ? along : length - along), entry.DirectionInto()));
            }
            return new Waypoint(goals) { Label = "a clear track", Arrival = Arrival.Any };
        }

        /// <summary>On the track stepped aside onto: the order goes on once the train given way to has passed.</summary>
        private void StoodAside(TrainState train)
        {
            detour = null;
            waitingToPass = asideFor;
            asideFor = -1;
            passWaitSince = clock;
            passCheckAt = double.NegativeInfinity;
            avoidOccupied = false;
            blockedSince = double.NaN;
            planFailures = 0;
            Replan();
            controller.Reset();
            Explain(EngineerReason.GivingWay, "Stood aside; waiting for the other train to pass");
        }

        /// <summary>
        /// Whether the train stood aside for still has to pass: its engineer
        /// still drives it, and its way on runs against the route just
        /// planned. A long wait (the other stopped for good) ends it.
        /// </summary>
        private bool StillToPass(IEngineerWorld world)
        {
            if (route == null || board == null || !board.TryGet(waitingToPass, out var other, out _, out _) || other.WayAhead(out _, out _) == null)
                return false;
            if (clock - passWaitSince > Settings.PassWaitMax)
            {
                Note = "the train it stood aside for didn't pass; going on";
                return false;
            }
            return other.OpposesAhead(route);
        }

        /// <summary>
        /// Whether the train met face to face, giving way, still has a way
        /// to run over this one's route ahead: its engineer drives it on a
        /// route that shares a track with it, either way.
        /// </summary>
        private bool GivingWayAhead(IEngineerWorld world)
        {
            if (board == null || route == null || !board.TryGet(metWith, out var other, out _, out _) || ReferenceEquals(other, this) || other.route == null)
                return false;
            for (var l = legIndex; l < route.Legs.Count; l++)
            {
                var pieces = route.Legs[l].Pieces;
                for (var i = l == legIndex ? Math.Max(0, pieceHint) : 0; i < pieces.Count; i++)
                {
                    if (other.UsesAhead(pieces[i].Track))
                        return true;
                }
            }
            return false;
        }

        /// <summary>Its route and where its train is on it; without one, the way it wanted before the train it met.</summary>
        private Route WayAhead(out int leg, out int piece)
        {
            leg = route != null ? legIndex : metLeg;
            piece = Math.Max(0, route != null ? pieceHint : metPiece);
            return route ?? metRoute;
        }

        private bool StepsAsideFor(int train) => detour != null && asideFor == train || waitingToPass == train;

        /// <summary>Whether this engineer's way, from where its train is now, runs over a track.</summary>
        private bool UsesAhead(int track)
        {
            var way = WayAhead(out var leg, out var piece);
            if (way == null)
                return false;
            for (var l = leg; l < way.Legs.Count; l++)
            {
                var pieces = way.Legs[l].Pieces;
                for (var i = l == leg ? piece : 0; i < pieces.Count; i++)
                {
                    if (pieces[i].Track == track)
                        return true;
                }
            }
            return false;
        }

        /// <summary>Whether this engineer's way, from where its train is now, runs any track of <paramref name="other"/> the other way.</summary>
        private bool OpposesAhead(Route other)
        {
            var way = WayAhead(out var leg, out var piece);
            if (way == null)
                return false;
            for (var l = leg; l < way.Legs.Count; l++)
            {
                var pieces = way.Legs[l].Pieces;
                for (var i = l == leg ? piece : 0; i < pieces.Count; i++)
                {
                    var mine = pieces[i];
                    for (var ol = 0; ol < other.Legs.Count; ol++)
                    {
                        var theirs = other.Legs[ol].Pieces;
                        for (var oi = 0; oi < theirs.Count; oi++)
                        {
                            if (theirs[oi].Track == mine.Track && theirs[oi].Direction != mine.Direction)
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        private bool Plan(Waypoint wp, TrainState train, IEngineerWorld world)
        {
            // After a failure, again when the standing cars have changed (and no sooner than
            // the interval), or after a wait that doubles each time: a switch held by
            // another engineer, or a train that has moved off, shows only by looking.
            if (planFailures > 0)
            {
                var since = clock - lastPlanAttempt;
                var wait = Math.Min(Settings.ReplanIntervalMax, Settings.ReplanInterval * Math.Pow(2, Math.Min(planFailures - 1, 16)));
                if (since < Settings.ReplanInterval || (since < wait && world.Occupancy.StandingStamp == failedStamp))
                {
                    // A temporary hold or partial scan can replace what was
                    // displayed without changing the outstanding route failure.
                    if (Reason != retryExplanation.Reason || Status != retryExplanation.Text)
                        Explain(retryExplanation.Reason, retryExplanation.Text);
                    return false;
                }
            }
            lastPlanAttempt = clock;
            var avoid = avoidOccupied;
            if (!wp.Resize(train))
            {
                Status = "Waiting for the order to be replanned";
                retryExplanation = (Reason, Status);
                return false;
            }
            var wanted = Leader(wp.Arrival, train, wp.IntoDeadEnd, wp.Action == WaypointAction.Couple);
            if (!TryPlan(wp, train, world, avoid, wanted, out var failure, out var missed))
            {
                if (failure == RouteFailure.NoPath && Math.Abs(train.SpeedTowardA) < 0.1
                    && !world.Occupancy.ScanIncomplete && world is ITurntableControl tables
                    && tables.TryAlign(wp, train, wanted, avoid, Settings.MaxSpeed))
                {
                    planFailures = 0;
                    Explain(EngineerReason.None, "Lining up the turntable");
                    return false;
                }
                Status = failure == RouteFailure.GoalUnderTrain ? "The waypoint is under the train"
                    : failure == RouteFailure.BadTrack ? "Train or waypoint not on the network"
                    : fouledOnTheWay ? "No route to the waypoint: cars foul a switch on the way"
                    : wrongWayOnly ? $"No route to the waypoint {Describe(wp.Arrival)}"
                    : "No route to the waypoint";
                Reason = failure == RouteFailure.GoalUnderTrain ? EngineerReason.GoalUnderTrain
                    : failure == RouteFailure.BadTrack ? EngineerReason.BadTrack
                    : fouledOnTheWay ? EngineerReason.RouteFouled
                    : wrongWayOnly ? EngineerReason.WrongArrival : EngineerReason.NoRoute;
                retryExplanation = (Reason, Status);
                if (planFailures == 0)
                    Note = Status + ". Waiting and retrying";
                planFailures++;
                failedStamp = world.Occupancy.StandingStamp;
                return false;
            }
            planFailures = 0;
            retryExplanation = default;
            // Asked to arrive a certain way, or at a certain end, and no route does: go anyway, and say so.
            wp.ArrivalMet = !missed;
            var label = wp.Label ?? "the waypoint";
            string note = null;
            if (missed && IsFacing(wp))
            {
                // A coupling's facing is the default, no choice of the player's (no control sets it): logged, once an order.
                if (!ReferenceEquals(facingLoggedFor, wp))
                {
                    facingLoggedFor = wp;
                    var how = train.LightEngine
                        ? Describe(wp.Arrival == Arrival.BackFirst ? Arrival.FrontFirst : Arrival.BackFirst, coupling: true)
                        : Describe(Arrival.LocoFirst);
                    LogNote = facingGivenUp.HasValue
                        ? $"coupling to {label} {how}: "
                          + $"turning it first would add about {Math.Max(0, Math.Round(facingGivenUp.Value.Meters / 100) * 100):F0} m and {Math.Max(0, facingGivenUp.Value.Reversals)} reversals"
                        : $"no way to turn it to couple to {label} {(train.LightEngine ? Describe(wp.Arrival, coupling: true) : Describe(Arrival.CarsFirst))}; coupling anyway";
                }
            }
            else if (missed)
            {
                note = wp.Action == WaypointAction.Couple
                    ? $"no way to turn it to couple to {label} {Describe(wp.Arrival, coupling: true)}; coupling anyway"
                    : $"no route brings it onto {label} {Describe(wp.Arrival)}; going anyway";
            }
            var instead = wp.Goal.Instead;
            if (instead != null)
                note = note == null ? $"{label}: {instead}" : $"{label}: {instead}; and {note}";
            // Said once an order, not at every replan.
            if (note != null && !(ReferenceEquals(notedFor, wp) && note == lastNote))
                Note = note;
            notedFor = wp;
            lastNote = note;
            return true;
        }

        private Waypoint notedFor;
        private string lastNote;

        // Set by a search that was refused a switch for the cars fouling it: the likeliest reason it found no route.
        private bool fouledOnTheWay;

        // Set when an order that must arrive one way round found no route that does.
        private bool wrongWayOnly;

        // Set when a light loco couples facing the other way, as turning it would have cost more than the allowance: what turning adds.
        private (double Meters, int Reversals)? facingGivenUp;

        // The order whose facing has been logged: its numbers change as it replans, the line is written once.
        private Waypoint facingLoggedFor;

        internal static bool IsFacing(Waypoint wp) =>
            wp.Action == WaypointAction.Couple && (wp.Arrival == Arrival.BackFirst || wp.Arrival == Arrival.FrontFirst);

        /// <summary>The consist end an arrival asks to lead the last leg; null for any.</summary>
        public static ConsistEnd? Leader(Arrival arrival, TrainState train, bool intoDeadEnd = false, bool coupling = false)
        {
            var light = train.LightEngine;
            var carsMeet = coupling && !light;
            switch (arrival)
            {
                case Arrival.CarsFirstIntoDeadEnd:
                    return light || !intoDeadEnd ? (ConsistEnd?)null : train.LocoEnd.Other();
                case Arrival.CarsFirst:
                    return light ? (ConsistEnd?)null : train.LocoEnd.Other();
                case Arrival.LocoFirst:
                    return light ? (ConsistEnd?)null : train.LocoEnd;
                case Arrival.FrontFirst:
                    return carsMeet ? train.LocoEnd.Other() : train.LocoFront;
                case Arrival.BackFirst:
                    return carsMeet ? train.LocoEnd.Other() : train.LocoFront.Other();
                default:
                    return null;
            }
        }

        /// <summary>An arrival as the player reads it: "cars first"; for a coupling, which way the loco faces the cars.</summary>
        public static string Describe(Arrival arrival, bool coupling = false)
        {
            if (coupling && arrival == Arrival.BackFirst)
                return "facing away from them";
            if (coupling && arrival == Arrival.FrontFirst)
                return "facing them";
            switch (arrival)
            {
                case Arrival.CarsFirst:
                case Arrival.CarsFirstIntoDeadEnd:
                    return "cars first";
                case Arrival.LocoFirst:
                    return "loco first";
                case Arrival.FrontFirst:
                    return "front first";
                case Arrival.BackFirst:
                    return "back first";
                default:
                    return "either way";
            }
        }

        /// <summary>The last thing worth telling the player about an order (cleared when read).</summary>
        public string Note { get; set; }

        /// <summary>The last thing worth logging about an order but not telling the player (cleared when read).</summary>
        public string LogNote { get; set; }

        /// <summary>
        /// Why the engineer stands and starts no order for the moment, said
        /// as its status; null lets it work its queue. A job run sets it
        /// while its next moves are planned off the game's thread, so an
        /// order waiting behind the run doesn't set off in between.
        /// </summary>
        public string Holding { get; set; }

        /// <summary>Whether the order at the head of the queue is a wait only the player's release ends.</summary>
        public bool AwaitsRelease => Mode == EngineerMode.Waypoints && detour == null && queue.Count > 0
            && queue[0].WaitCondition?.NeedsRelease == true;

        public EngineerReason HoldReason { get; set; } = EngineerReason.ExternalHold;

        /// <summary>Plans the order's cheapest route (<see cref="RoutePlanner"/>) and readies the engineer to run it.</summary>
        private bool TryPlan(Waypoint wp, TrainState train, IEngineerWorld world, bool avoid, ConsistEnd? lastLeader,
            out RouteFailure failure, out bool missed)
        {
            var plan = RoutePlanner.Plan(wp, train, world, lastLeader, avoid, maxSpeed: Settings.MaxSpeed);
            fouledOnTheWay = plan.FouledOnTheWay;
            wrongWayOnly = plan.WrongWayOnly;
            facingGivenUp = plan.FacingGivenUp;
            failure = plan.Failure;
            missed = plan.ArrivalMissed;
            route = plan.Route;
            if (route == null)
                return false;
            wp.Choose(plan.GoalIndex);
            waypointAt = route.Legs[route.Legs.Count - 1].Length;
            if (wp.Action == WaypointAction.Couple)
                route = ExtendLastLeg(route, world, CoupleSearch);
            legIndex = 0;
            pieceHint = 0;
            planner = BuildPlanner(world.Graph, route.Legs[0], train.Length);
            var first = route.Legs[0].Leader;
            AddLimitsUnderTrain(planner, world, first == ConsistEnd.A ? train.EndA : train.EndB,
                first == ConsistEnd.A ? train.OutwardA : train.OutwardB, train.Length);
            controller.Reset();
            return true;
        }

        /// <summary>The route with its last leg run on past the waypoint, along the switches as set, to find cars to couple to.</summary>
        private static Route ExtendLastLeg(Route route, IEngineerWorld world, double distance)
        {
            var legs = new List<RouteLeg>(route.Legs);
            var last = legs[legs.Count - 1];
            var lastPiece = last.Pieces[last.Pieces.Count - 1];
            var end = last.PositionAt(last.Length);
            var more = TrackWalker.Walk(world.Graph, end, lastPiece.Direction, distance, world.SelectedBranch, last.Leader, out _);
            var pieces = new List<RoutePiece>(last.Pieces);
            foreach (var p in more.Pieces)
            {
                if (p.Length > 1e-6)
                    pieces.Add(p);
            }
            var switches = new List<SwitchSetting>(last.Switches);
            foreach (var sw in more.Switches)
                switches.Add(new SwitchSetting(sw.Junction, sw.Branch, last.Length + sw.AtDistance));
            legs[legs.Count - 1] = new RouteLeg(pieces, switches, last.Leader, false, last.StartOverlap);
            return new Route(legs);
        }

        private SpeedPlanner BuildPlanner(TrackGraph graph, RouteLeg leg, double trainLength) =>
            SpeedPlanner.ForLeg(graph, leg, trainLength, Settings.JunctionSpeed);

        /// <summary>
        /// A leg that starts at the leading end knows nothing of the track
        /// under the train behind it: the limits there hold until the tail
        /// is clear of them, as any limit does. Found by walking back the
        /// train's length along the switches as they lie (they lie under
        /// the train).
        /// </summary>
        private static void AddLimitsUnderTrain(SpeedPlanner planner, IEngineerWorld world, TrackPosition front, TrackDirection outward, double trainLength)
        {
            if (trainLength <= 1)
                return;
            var back = TrackWalker.Walk(world.Graph, front, outward.Reverse(), trainLength, world.SelectedBranch, ConsistEnd.A, out _);
            for (var i = 0; i < back.Pieces.Count; i++)
            {
                var piece = back.Pieces[i];
                var limit = world.Graph.Limits(piece.Track).MinLimit(piece.From, piece.To);
                if (!double.IsPositiveInfinity(limit))
                    planner.Add(new SpeedZone(-LocateTolerance - 1, trainLength - back.PieceStart(i), limit));
            }
        }

        private void TickWalk(double dt, TrainState train, IEngineerWorld world, ref EngineerOutput output)
        {
            if (Holding != null)
            {
                Explain(HoldReason, Holding);
                output.Controls = Hold(train);
                return;
            }
            var leader = Toward;
            var front = leader == ConsistEnd.A ? train.EndA : train.EndB;
            var outward = leader == ConsistEnd.A ? train.OutwardA : train.OutwardB;
            var speed = leader == ConsistEnd.A ? train.SpeedTowardA : -train.SpeedTowardA;
            if (MovingTheWrongWay(leader, speed, train, ref output))
                return;
            var braking = Braking(train, leader);
            var cap = Mode == EngineerMode.Road ? RoadSpeed : Math.Min(Settings.YardSpeed, Settings.MaxSpeed);
            if (train.DrivetrainMaxSpeed > 0)
                cap = Math.Min(cap, train.DrivetrainMaxSpeed);
            cap = Math.Min(cap, SnowDowngradeSpeed(Adhesion(train), Downhill(train, leader)));
            var lookahead = Math.Max(250, braking.DistanceToSlow(Math.Max(speed, cap), 0) + 150);

            double progress = 0;
            var located = walk != null && walk.TryLocate(front, walkHint, LocateTolerance, out progress, out walkHint);
            // Road: re-walk as the train moves on or every couple of seconds (switches change).
            // Yard: walk once, for the distance ordered.
            var stale = Mode == EngineerMode.Road && (clock - walkedAt > 2 || progress > 100);
            if (!located || stale)
            {
                if (Mode == EngineerMode.Yard && walk != null && located == false && walkedAt > double.NegativeInfinity)
                {
                    // A yard move that lost its path stops where it is.
                    YardDistance = 0;
                }
                var distance = Mode == EngineerMode.Road ? lookahead + 200 : YardDistance;
                walk = TrackWalker.Walk(world.Graph, front, outward, Math.Max(0.01, distance), world.SelectedBranch, leader, out walkEnd);
                walkPlanner = SpeedPlanner.ForLeg(world.Graph, walk, train.Length, Settings.JunctionSpeed);
                AddLimitsUnderTrain(walkPlanner, world, front, outward, train.Length);
                walkHint = 0;
                walkedAt = clock;
                progress = 0;
            }

            var stopAt = double.PositiveInfinity;
            var reason = "";
            if (Mode == EngineerMode.Yard && walkEnd == WalkEnd.Distance)
            {
                stopAt = walk.Length;
                reason = "end of move";
            }
            else if (walkEnd != WalkEnd.Distance)
            {
                stopAt = walk.Length - (walkEnd == WalkEnd.DeadEnd ? Settings.BufferStandoff : Settings.SwitchStandoff);
                reason = walkEnd == WalkEnd.DeadEnd ? "end of track" : "a switch set against it";
            }
            var obstacle = world.Occupancy.FirstAhead(walk, progress, walkHint, lookahead, owner, out _);
            if (obstacle - Settings.CarGap < stopAt)
            {
                stopAt = obstacle - Settings.CarGap;
                reason = "cars ahead";
            }
            var fouledStop = FouledSwitchAhead(walk, progress, lookahead, world, out _, out _);
            if (fouledStop < stopAt)
            {
                stopAt = fouledStop;
                reason = "cars fouling a switch";
            }

            Progress = progress;
            StopAt = stopAt;
            TargetSpeed = walkPlanner.TargetSpeed(progress, cap, stopAt, braking);
            output.Toward = leader;
            var uphill = output.Toward == ConsistEnd.B ? -train.RiseTowardA : train.RiseTowardA;
            var downhill = uphill < -controller.Tuning.GradeStartFrom;
            var needHoldHb = cap > 0.01 ? NeededHoldHandbrakes(train, uphill, downhill, extraHoldHandbrakes) : 0;
            var willWait = DepartureWait(train, uphill, speed);
            var holdForHandbrakes = cap > 0.01 && willWait && !AirReady(train, downhill) && needHoldHb > 0 && train.HandbrakesOn < needHoldHb;
            var availableHb = train.HandbrakeCars > 0 ? train.HandbrakeCars : train.WagonCount;
            var pipeEmptyForBrake = train.AirKnown && train.CarPipeMin < 1.5 && availableHb > 0 && train.HandbrakesOn >= availableHb;
            output.Controls = controller.Update(new ControlInput
            {
                Speed = speed,
                Target = TargetSpeed,
                TargetAhead = walkPlanner.TargetSpeed(progress + Math.Max(0, speed) * braking.Delay, cap, stopAt, braking),
                HasTargetAhead = true,
                ToStop = stopAt - progress,
                Halt = cap <= 0.01,
                Dt = dt,
                BrakesDragging = !AirReady(train, downhill),
                CarBrakesApplied = !CylindersReleased(train),
                HandbrakesOn = train.HandbrakesOn > 0,
                ProvePull = ProvePullBeforeRelease(train, uphill, output.Toward),
                HoldForHandbrakes = holdForHandbrakes,
                PipeEmptyForBrake = pipeEmptyForBrake,
                Slipping = train.Slipping,
                SlipLevel = train.SlipLevel,
                MotorHeat = train.MotorHeat,
                Uphill = uphill,
                AmpsShare = train.MotorAmpsShare,
                MotorCurrentKnown = train.HasMotorCurrent,
                GripShare = train.GripShare,
                ChestKnown = train.Steam && train.SteamFeed > 1 && !double.IsNaN(train.SteamChest),
                ChestPressure = train.SteamChest,
                FeedPressure = train.SteamFeed,
                TrainMass = train.TrainMass,
                GripForce = train.GripForce,
                FinalDeceleration = FinalDecelerationFor(train, braking),
                UnsandedGripShare = train.UnsandedGripShare,
                PowerCut = train.PowerCut,
                LocoMassShare = train.LocoMassShare,
                LocoBrakeCylinderShare = train.LocoBrakeCylinderShare,
                CarCount = train.CarCount,
                RailAdhesion = train.RailAdhesion,
                SandLevel = train.SandLevel,
                WheelSliding = train.WheelSliding,
                WheelSlideLevel = train.WheelSlideLevel,
                LocoWheelSliding = train.LocoWheelSliding,
            }, Controls(train));
            if (WaitForAir(train, uphill, holdForHandbrakes ? needHoldHb : 0, ref output))
                return;

            var stopped = Math.Abs(speed) < 0.05;
            if (stopped && stopAt - progress < 3)
            {
                if (Mode == EngineerMode.Yard && reason == "end of move")
                {
                    YardDistance = 0;
                    Status = "Yard move done";
                }
                else
                {
                    Status = "Stopped: " + reason;
                }
            }
            else
            {
                // Said for a few seconds after hot motors last held the power back, so it doesn't flicker.
                hotSaid = output.Controls.HotMotors ? HotSaidSeconds : Math.Max(0, hotSaid - dt);
                if (Mode == EngineerMode.Road && hotSaid > 0)
                    Say(train.HasMotorCurrent ? StatusKind.RoadHot : StatusKind.RoadHotDrivetrain, (int)Math.Round(cap * 3.6), (int)Math.Round(train.MotorHeat));
                else if (Mode == EngineerMode.Road)
                    Say(StatusKind.Road, (int)Math.Round(cap * 3.6));
                else
                    Say(StatusKind.YardMove, (int)Math.Round(Math.Max(0, stopAt - progress)));
            }
        }

        // The statuses said every tick while a train runs are built again only when their figure
        // changes: a string a tick, five ticks a second, an engineer, is garbage for nothing.
        private enum StatusKind
        {
            None,
            Running,
            RunningIn,
            Road,
            RoadHot,
            RoadHotDrivetrain,
            YardMove,
        }

        private const double HotSaidSeconds = 5;
        private double hotSaid;

        private StatusKind saidKind;
        private int saidFigure;
        private int saidOf;
        private Waypoint saidFor;
        private string said;

        private void Say(StatusKind kind, int figure, int of = 0)
        {
            if (kind != saidKind || figure != saidFigure || of != saidOf || !ReferenceEquals(Status, said))
            {
                saidKind = kind;
                saidFigure = figure;
                saidOf = of;
                said = kind == StatusKind.RunningIn ? $"Running in to couple, {figure} m"
                    : kind == StatusKind.Road ? $"Road, {figure} km/h"
                    : kind == StatusKind.RoadHot ? $"Road, {figure} km/h; easing off: traction motors {of} °C"
                    : kind == StatusKind.RoadHotDrivetrain ? $"Road, {figure} km/h; easing off: drivetrain hot"
                    : $"Yard move, {figure} m to go";
            }
            Status = said;
        }

        private void SayRunning(Waypoint wp, int leg, int legs)
        {
            if (saidKind != StatusKind.Running || saidFigure != leg || saidOf != legs || !ReferenceEquals(saidFor, wp) || !ReferenceEquals(Status, said))
            {
                saidKind = StatusKind.Running;
                saidFigure = leg;
                saidOf = legs;
                saidFor = wp;
                said = $"Running to {wp.Label ?? "waypoint"} ({leg}/{legs})";
            }
            Status = said;
        }

        /// <summary>Whether an earlier pass of the same switch on the leg is still ahead of the leading end.</summary>
        internal static bool WantedSooner(IReadOnlyList<SwitchSetting> switches, int index, double progress)
        {
            var junction = switches[index].Junction;
            for (var k = 0; k < index; k++)
            {
                if (switches[k].Junction == junction && switches[k].AtDistance > progress)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Where on the leg the train must stop for the first switch ahead
        /// with cars fouling it from another branch, and the switch's own
        /// setting (<paramref name="at"/>). Returns infinity if none. Facing the
        /// points (from the stem), that is short of the points: the cars
        /// stand alongside the track beyond them. Trailing (down a branch),
        /// it is short of where the branches close on each other, the reach
        /// back from the points; and a train already within that reach is
        /// held only by cars nearer the points than it is.
        /// </summary>
        private double FouledSwitchAhead(RouteLeg leg, double progress, double lookahead, IEngineerWorld world,
            out SwitchSetting at, out double foulReach)
        {
            foulReach = Fouling.Reach;
            var switches = leg.Switches;
            for (var i = 0; i < switches.Count; i++)
            {
                var sw = switches[i];
                // Once the leading end is past the points, the train is committed.
                if (sw.AtDistance <= progress)
                    continue;
                if (sw.AtDistance - Fouling.Reach > progress + lookahead)
                    break;
                var trailing = leg.Pieces[leg.PieceIndexAt(sw.AtDistance - 0.01)].Track != world.Graph.Junction(sw.Junction).StemTrack;
                if (!trailing)
                {
                    if (sw.AtDistance > progress + lookahead)
                        break;
                    if (Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, sw.Junction, sw.Branch, owner))
                    {
                        at = sw;
                        return sw.AtDistance - Settings.CarGap;
                    }
                    continue;
                }
                var reach = Math.Min(Fouling.Reach, sw.AtDistance - progress + TrailingMargin);
                if (Fouling.OtherBranchesFouled(world.Graph, world.Occupancy, sw.Junction, sw.Branch, owner, reach))
                {
                    at = sw;
                    foulReach = reach;
                    return sw.AtDistance - Fouling.Reach - Settings.CarGap;
                }
            }
            at = default;
            return double.PositiveInfinity;
        }

        /// <summary>Coming down a branch inside the fouling reach, cars on another branch this much farther from the points than the leading end still count as ahead of it, m.</summary>
        private const double TrailingMargin = 4;

        /// <summary>
        /// Moving against the way it should go (a new order given at speed,
        /// a replan that leads with the other end, rolling back): brake to a
        /// stand first, the reverser left alone, before anything else.
        /// </summary>
        private bool MovingTheWrongWay(ConsistEnd leader, double speed, TrainState train, ref EngineerOutput output)
        {
            // Changing ends means moving the reverser: only at a stand. With the
            // reverser already set this way, only a real roll back counts; from
            // neutral, any motion against the way it should go.
            var reverser = train.Reverser ?? lastToward;
            var uphill = leader == ConsistEnd.A ? train.RiseTowardA : -train.RiseTowardA;
            var slowRollback = train.Controls.SlowAir && uphill >= Tuning.GradeStartFrom && speed < 0;
            bool ok;
            if (!reverser.HasValue)
                ok = speed >= -StandingSpeed;
            else if (reverser.Value != leader)
                ok = Math.Abs(speed) <= StandingSpeed;
            else
                ok = slowRollback ? speed > -Tuning.StandingBelow : speed >= -WrongWaySpeed;
            if (ok)
                return false;
            if (slowRollback && (controller.GuardedStart || (controller.StartingUphill
                && !train.Controls.ContinuousThrottle && Adhesion(train) < Tuning.PoorRailAdhesion)))
            {
                output.Toward = leader;
                GiveUp(train, ref output, CantMove.Grip);
                output.Toward = null;
                return true;
            }
            controller.Reset();
            TargetSpeed = 0;
            output.Toward = null;
            output.Controls = new ControlOutput
            {
                TrainBrake = train.Controls.HasTrainBrake ? (slowRollback ? 1 : 0.8) : 0,
                LocoBrake = 1,
                DynamicBrake = 0,
            };
            Status = "Stopping before it can go the other way";
            return true;
        }

        /// <summary>
        /// The most speed down a grade on rail below <see cref="SpeedController.SnowAdhesion"/>: 30 km/h at 1 %,
        /// less 1 km/h per 0.1 % steeper, at least 15 km/h; no limit on gentler grades or better
        /// rail. Down a grade on snow the brake that holds the speed leaves little to stop with
        /// (a loaded DE2 at 33 km/h down 2.1 % on snowdrift kept gaining with the train brake at
        /// 0.45, 2026-12-04), so the stop has to start from a speed the rest of the brake can take off.
        /// </summary>
        public static double SnowDowngradeSpeed(double adhesion, double downhill)
        {
            if (adhesion >= SpeedController.SnowAdhesion || downhill < 0.01)
                return double.PositiveInfinity;
            return Math.Max(15.0, 30.0 - 1000.0 * (downhill - 0.01)) / 3.6;
        }

        /// <summary>Mean downgrade under the consist when its leading end reaches the stop.</summary>
        public static double StopDescent(TrackGraph graph, RouteLeg leg, double stop, double length)
        {
            var drop = 0.0;
            var span = 0.0;
            for (var i = leg.Pieces.Count - 1; i >= 0; i--)
            {
                var start = leg.PieceStart(i);
                var piece = leg.Pieces[i];
                if (start >= stop)
                    continue;
                if (start + piece.Length <= stop - length)
                    break;
                var grades = graph.Grades(piece.Track);
                if (grades == null)
                    continue;
                var sign = (int)piece.Direction;
                var a = piece.From + sign * Math.Max(0, stop - length - start);
                var b = piece.From + sign * Math.Min(piece.Length, stop - start);
                var width = graph.Length(piece.Track) / grades.Length;
                var lo = Math.Min(a, b);
                var hi = Math.Max(a, b);
                for (var j = Math.Max(0, (int)(lo / width)); j < grades.Length && j * width < hi; j++)
                {
                    var meters = Math.Min(hi, (j + 1) * width) - Math.Max(lo, j * width);
                    drop -= sign * grades[j] * meters;
                    span += meters;
                }
            }
            return span > 0 ? Math.Max(0, drop / span) : 0;
        }

        /// <summary>The grade under the train falling the way it is led, 0 on the level or uphill.</summary>
        private static double Downhill(TrainState train, ConsistEnd leader) =>
            Math.Max(0, leader == ConsistEnd.B ? train.RiseTowardA : -train.RiseTowardA);

        private static double Adhesion(TrainState train) =>
            train.RailAdhesion > 0 ? Math.Max(0.2, Math.Min(1.0, train.RailAdhesion)) : 1.0;

        private static BrakingModel ScaleForAdhesion(BrakingModel model, double adhesion, bool slowAir = false)
        {
            if (adhesion >= 0.99)
                return model;
            var factor = slowAir ? Math.Min(1.0, adhesion * 1.25) : adhesion;
            return new BrakingModel(Math.Max(0.04, model.Deceleration * factor), model.Delay);
        }

        private double FinalDecelerationFor(TrainState train, BrakingModel braking)
        {
            if (IndependentOnly(train))
                return braking.Deceleration;
            var adhesion = Adhesion(train);
            if (adhesion >= 0.99)
                return 0;
            var baseFinal = train.Controls.SlowAir ? controller.Tuning.AirFinalDeceleration : controller.Tuning.FinalDeceleration;
            return Math.Max(0.05, baseFinal * adhesion);
        }

        private BrakingModel Braking(TrainState train, ConsistEnd leader)
        {
            var adhesion = Adhesion(train);
            if (!train.Controls.HasTrainBrake)
            {
                var light = train.Controls.ManualLapLocoBrake
                    ? new BrakingModel(Math.Min(Settings.LightBraking.Deceleration, 0.22), Math.Max(Settings.LightBraking.Delay, 4.0))
                    : Settings.LightBraking;
                return ScaleForAdhesion(light, adhesion);
            }
            if (IndependentOnly(train))
                // Under Realistic Brakes, a loco's independent brake with a loaded car behind builds
                // more slowly and delivers less deceleration than LightBraking * massShare suggests;
                // plan conservatively so the final stop never overshoots on the independent alone.
                return ScaleForAdhesion(
                    new BrakingModel(Math.Max(0.05, Math.Min(Settings.TrainBraking.Deceleration, Settings.LightBraking.Deceleration * 0.65 * train.LocoMassShare)),
                        Math.Max(Settings.LightBraking.Delay, 3.0)),
                    adhesion);
            if (train.Controls.SlowAir)
                return ScaleForAdhesion(SlowAirModel(Settings.SlowAirBraking, controller.AirHolding), adhesion, slowAir: true);
            var service = ScaleForAdhesion(Settings.TrainBraking, adhesion);
            // Near the adhesion floor most of the cars' usable braking goes
            // into holding the descent. Leave room to slow on the engine.
            if (adhesion < SpeedController.DeepSnowAdhesion && Downhill(train, leader) >= controller.Tuning.SnowGradeFrom)
                return new BrakingModel(Math.Min(service.Deceleration, 0.025), service.Delay);
            return service;
        }

        /// <summary>
        /// Under slow air, whether the locos' own brake can stop the train
        /// as hard as the train brake is planned to: a short cut in a yard,
        /// worked on the independent as a crew would, so no application has
        /// to come off (most of a minute on European brakes in G) before
        /// the next move.
        /// </summary>
        public bool IndependentOnly(TrainState train) =>
            train.Controls.SlowAir && train.LocoMassShare > 0
            && Settings.LightBraking.Deceleration * 0.65 * train.LocoMassShare * Adhesion(train) >= Settings.SlowAirBraking.Deceleration;

        /// <summary>The controls as the engineer works them: a short cut under slow air prefers the independent alone, falling back to air only if the independent saturates.</summary>
        private ControlCapabilities Controls(TrainState train)
        {
            var caps = train.Controls;
            if (IndependentOnly(train))
                caps.PreferIndependent = true;
            return caps;
        }

        /// <summary>
        /// The slow-air braking planned for: the setting, less the share of
        /// the brake a grade is taking just to hold the speed (a train that
        /// needs half its brake to hold a downgrade has half left to stop).
        /// </summary>
        public static BrakingModel SlowAirModel(BrakingModel planned, double holding) =>
            new BrakingModel(planned.Deceleration * Math.Max(0.25, 1 - Math.Max(0, holding)), planned.Delay);

        private double holdTarget;

        // Use the normal service stop and wheel-slide controls until stationary.
        // There is no marker to overrun and a hold must never ask for power.
        private ControlOutput StopForHold(TrainState train, double dt)
        {
            var speed = Math.Abs(train.SpeedTowardA);
            var uphill = train.SpeedTowardA >= 0 ? train.RiseTowardA : -train.RiseTowardA;
            var braking = Braking(train, train.SpeedTowardA >= 0 ? ConsistEnd.A : ConsistEnd.B);
            // Start about half service (1.5 m/s over the target), then lower
            // the target at the planned service rate if the brakes fall behind.
            // Follow faster deceleration down so we never release a reduction.
            holdTarget = Math.Max(0, Math.Min(speed - 1.5, holdTarget - braking.Deceleration * dt));
            var controls = controller.Update(new ControlInput
            {
                Speed = speed,
                Target = holdTarget,
                // Use the close-work threshold through the gap above HoldStopped.
                Tight = speed <= controller.Tuning.BrakeOnOverspeed,
                ToStop = double.PositiveInfinity,
                Halt = true,
                Dt = dt,
                Slipping = train.Slipping,
                SlipLevel = train.SlipLevel,
                MotorHeat = train.MotorHeat,
                Uphill = uphill,
                AmpsShare = train.MotorAmpsShare,
                MotorCurrentKnown = train.HasMotorCurrent,
                GripShare = train.GripShare,
                ChestKnown = train.Steam && train.SteamFeed > 1 && !double.IsNaN(train.SteamChest),
                ChestPressure = train.SteamChest,
                FeedPressure = train.SteamFeed,
                TrainMass = train.TrainMass,
                GripForce = train.GripForce,
                FinalDeceleration = FinalDecelerationFor(train, braking),
                UnsandedGripShare = train.UnsandedGripShare,
                PowerCut = train.PowerCut,
                LocoMassShare = train.LocoMassShare,
                LocoBrakeCylinderShare = train.LocoBrakeCylinderShare,
                CarCount = train.CarCount,
                RailAdhesion = train.RailAdhesion,
                SandLevel = train.SandLevel,
                WheelSliding = train.WheelSliding,
                WheelSlideLevel = train.WheelSlideLevel,
                LocoWheelSliding = train.LocoWheelSliding,
            }, Controls(train));
            controls.Throttle = 0;
            controls.FinishGradeStop &= !train.WheelSliding && !train.Slipping;
            return controls;
        }

        /// <summary>
        /// The train held where it stands. Under slow air the train brake
        /// stays as set between orders (setting it would only mean waiting
        /// for it to come off again), and goes on for a long stand with no
        /// orders, or to stop a train still on the move.
        /// </summary>
        /// <summary>Whether the train stands at the start of a long wait, whatever else holds it just then.</summary>
        private bool AtLongWait(TrainState train) => Mode == EngineerMode.Waypoints && queue.Count != 0 && detour == null
            && queue[0].Here && queue[0].WaitCondition?.LongStand == true && Math.Abs(train.SpeedTowardA) < StandingSpeed;

        private ControlOutput Hold(TrainState train, bool emergency = false, bool longStand = false)
        {
            controller.Reset();
            var caps = emergency ? train.Controls : Controls(train);
            var held = controller.Held(caps, firm: queue.Count == 0 || emergency || longStand, speed: train.SpeedTowardA, grade: train.RiseTowardA);
            held.FinishGradeStop &= !train.WheelSliding && !train.Slipping;
            return held;
        }

        /// <summary>
        /// After the controller's update: if it is holding the train for its
        /// brakes to come off, says what it waits on, sets hand brakes before
        /// releasing air on a grade the independent can't hold, lets them off
        /// once charged with the independent full on, and warns when charging
        /// makes no progress or takes too long.
        /// </summary>
        private bool WaitForAir(TrainState train, double uphill, int holdTargetHandbrakes, ref EngineerOutput output)
        {
            if (controller.Resting)
            {
                Status = train.Steam
                    ? $"Can't get the train moving; shut off for a minute (try {controller.Stalls})"
                    : $"Can't get the train moving; resting the motors (try {controller.Stalls})";
                Reason = EngineerReason.Traction;
                return true;
            }
            // A full pipe cannot make up a shortage of brake force. Decide
            // before taking off a hand brake, including on an already charged cut.
            if (TargetSpeed > 0.01 && uphill < -Tuning.GradeStartFrom && train.Controls.SlowAir
                && train.FullBrakeResistance > 0 && train.GradePull > train.FullBrakeResistance
                && (Math.Abs(train.SpeedTowardA) < StandingSpeed
                    || (train.HandbrakesOn > 0 && Math.Abs(train.SpeedTowardA) < Tuning.StandingBelow)))
            {
                RefuseDescent(train, ref output, CantMove.InsufficientBrakes);
                output.ReleaseHandbrakes = false;
                output.SetHandbrakes = Math.Max(0, train.HandbrakeCars - train.HandbrakesOn);
                return true;
            }
            if (!controller.WaitingForAir)
            {
                airWaitSince = double.NaN;
                airChargePhase = 0;
                airProgressSince = double.NaN;
                airStallWarned = false;
                extraHoldHandbrakes = 0;
                return false;
            }
            if (double.IsNaN(airWaitSince))
                airWaitSince = clock;
            var downhill = uphill < -controller.Tuning.GradeStartFrom;
            var needCharge = NeedCharge(train, downhill);
            var available = train.HandbrakeCars > 0 ? train.HandbrakeCars : train.WagonCount;
            if (needCharge && available > 0 && train.HandbrakesOn >= available && controller.AirWaitCreep >= Settings.MaxAirWaitCreep)
            {
                RefuseDescent(train, ref output, CantMove.HoldCharge);
                return true;
            }
            if (controller.RollingDuringAirWait)
            {
                // The train crept during the wait and the controller reapplied full brakes:
                // once stopped, add more hand brakes if any freight cars remain unset.
                if (available > 0 && Math.Abs(train.RiseTowardA) >= controller.Tuning.GradeStartFrom)
                    extraHoldHandbrakes = Math.Min(available, Math.Max(extraHoldHandbrakes, train.HandbrakesOn) + Math.Max(2, available / 4));
                Explain(EngineerReason.Air, "Stopping before charging the train");
                return true;
            }
            if (holdTargetHandbrakes > 0 && train.HandbrakesOn < holdTargetHandbrakes)
            {
                output.SetHandbrakes = holdTargetHandbrakes - train.HandbrakesOn;
                Status = $"Setting {holdTargetHandbrakes} hand brake{(holdTargetHandbrakes == 1 ? "" : "s")} to charge the train";
                Reason = EngineerReason.Air;
                return true;
            }
            // The line charged, a cylinder stuck a little full: once it has stopped falling for
            // a while, go anyway (a shunt drags one car's brake no harm).
            if (train.AirKnown && !needCharge &&
                train.CarCylinderMax >= Settings.ReleasedCylinder && train.CarCylinderMax < Settings.LingeringCylinder)
            {
                if (double.IsNaN(lingerSince) || train.CarCylinderMax < lingerLowest - 0.05)
                {
                    lingerSince = clock;
                    lingerLowest = train.CarCylinderMax;
                }
                else if (clock - lingerSince > Settings.LingerSeconds)
                {
                    lingerAccepted = train.CarCount;
                    lingerSince = double.NaN;
                    Note = $"a car's brake stays on a little ({train.CarCylinderMax:F1} bar) with the line charged; going anyway (it may want bleeding)";
                }
            }
            else
            {
                lingerSince = double.NaN;
            }
            var cylindersReady = CylindersReleased(train);
            // On a grade, keep the hand brakes set while charging and releasing the cars' air so a
            // heavy consist can't creep away before it is ready to depart. Once charged and released,
            // let them off with the independent brake still held full on.
            var onGrade = Math.Abs(uphill) >= Tuning.GradeStartFrom;
            // A manual-lap valve can be in apply for several seconds before
            // the engine has any appreciable brake. Check the gauge as well.
            var buildingIndependent = onGrade && train.Controls.ManualLapLocoBrake
                && train.LocoBrakeCylinderShare >= 0 && train.LocoBrakeCylinderShare < 0.85;
            var provingPull = ProvePullBeforeRelease(train, uphill, output.Toward);
            var waitingForSteam = train.HandbrakesOn > 0 && train.Steam && NeedsUphillHold(train, uphill)
                && train.PowerCars - train.TenderCars == 1 && !needCharge && cylindersReady
                && !provingPull;
            if (train.HandbrakesOn > 0 && !train.Supply.Interrupted() && TargetSpeed > 0.01
                && !buildingIndependent && !waitingForSteam && (!onGrade || (!needCharge && cylindersReady)))
                output.ReleaseHandbrakes = !provingPull || controller.PullReady;
            // Track charging progress so a shut angle cock or parted hose warns within ~90 s
            // without falsely warning on a long train that is steadily charging.
            if (needCharge)
            {
                var phase = train.CarPipeMin < RequiredPipe(train) ? 1 : 2;
                var bottleneck = phase == 1 ? train.CarPipeMin : train.CarAuxMin;
                if (phase != airChargePhase || double.IsNaN(airProgressSince))
                {
                    airChargePhase = phase;
                    airProgressSince = clock;
                    airProgressBest = bottleneck;
                    airStallWarned = false;
                }
                else if (bottleneck >= airProgressBest + Settings.AirStallMinRise)
                {
                    airProgressBest = bottleneck;
                    airProgressSince = clock;
                    airStallWarned = false;
                }
                else if (!airStallWarned && clock - airProgressSince >= Settings.AirStallSeconds)
                {
                    airStallWarned = true;
                    Note = $"air pressure hasn't risen in {Settings.AirStallSeconds:F0} s ({AirStatus(train, downhill).ToLowerInvariant()}): is a hose apart or an angle cock shut?";
                }
            }
            else
            {
                airChargePhase = 0;
                airProgressSince = double.NaN;
                airStallWarned = false;
            }
            if (!airWarned && clock - airWaitSince > Settings.AirWaitWarning)
            {
                airWarned = true;
                Note = $"its brakes haven't come off in {Settings.AirWaitWarning / 60:F0} minutes ({AirStatus(train, downhill).ToLowerInvariant()}): is a hose apart or an angle cock shut?";
            }
            Status = controller.TakingUpPower ? "Taking up power against the brakes"
                : waitingForSteam && train.Reverser != output.Toward ? "Setting the reverser"
                : waitingForSteam ? "Waiting for steam and a tractive force reading"
                : buildingIndependent && train.HandbrakesOn > 0 && !needCharge && cylindersReady
                    ? "Waiting for the independent brake to apply" : AirStatus(train, downhill);
            Reason = EngineerReason.Air;
            return true;
        }
    }
}
