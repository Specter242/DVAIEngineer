using System;
using System.Collections.Generic;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIEngineer
{
    /// <summary>
    /// Only crews with work or a signal in progress need frame updates.
    /// Revisit the roster at the earliest idle deadline, on a new command,
    /// or once a second to collect vanished locomotives.
    /// </summary>
    internal sealed class FrameSchedule<T>
    {
        internal readonly List<T> Active = new List<T>();
        private float reviewAt;

        // A warehouse crew still needs a fresh scan to notice the player finished.
        // Only retry on its scheduled idle check. Empty crews have no work to resume.
        internal static bool NeedsScan(bool idle, bool hasJobs, bool incomplete) =>
            !idle || (hasJobs && incomplete);

        internal void Invalidate() => reviewAt = 0;

        internal bool BeginReview(float now)
        {
            if (now < reviewAt)
                return false;
            Active.Clear();
            reviewAt = now + 1f;
            return true;
        }

        internal bool Needed(float now, bool working, bool idle, float nextTick, bool signaling)
        {
            if (signaling)
                return true;
            if (!working)
                return false;
            if (!idle || nextTick <= now)
                return true;
            reviewAt = Math.Min(reviewAt, nextTick);
            return false;
        }
    }

    /// <summary>
    /// Runs crews from Unity's update loop. Idle frames check the tablet
    /// key and the roster deadline. Driving and conducting crews share
    /// car scans and tick a few times a second, spread across frames.
    /// </summary>
    internal sealed class Host : MonoBehaviour
    {
        private const float ScanInterval = 0.5f;

        private static Network network;
        private static float nextBuildAttempt;
        private static World world;
        private static readonly TrafficWatch traffic = new TrafficWatch();
        private static readonly List<Session> sessions = new List<Session>();
        private static readonly FrameSchedule<Session> schedule = new FrameSchedule<Session>();
        private float nextScan;
        private int tickCursor;

        internal static void Wake(Session session)
        {
            session.NextTick = Time.time;
            schedule.Invalidate();
        }

#if !PUBLIC_RELEASE
        internal static double SlowestUpdateMs { get; private set; }
        internal static double SlowestScanMs { get; private set; }
        internal static double UpdateMs { get; private set; }
        internal static int Updates { get; private set; }
        internal static int ScheduledScans { get; private set; }
        internal static int IdleTicks { get; private set; }
#endif

        public static Host Instance { get; private set; }

        public static IReadOnlyList<Session> Sessions => sessions;

        public static Network Network => EnsureWorld() ? network : null;

        public static World World => EnsureWorld() ? world : null;

        private bool updating;

#if !PUBLIC_RELEASE
        private SettingsDrawer drawer;
#endif

        private void Awake()
        {
            Instance = this;
            SceneManager.sceneLoaded += OnSceneLoaded;
            // The self-test's draw of the settings window is a component of its own, switched on
            // only while asked: Unity runs a layout pass (and allocates for it) every frame for any
            // enabled behaviour with an OnGUI, drawn or not.
#if !PUBLIC_RELEASE
            drawer = gameObject.AddComponent<SettingsDrawer>();
            drawer.enabled = false;
#endif
            Main.Log("host awake");
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (Instance == this)
                Instance = null;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (network == null)
                return;
            try
            {
                network.Crossings?.EnqueueScene(scene, Time.frameCount);
            }
            catch (Exception e)
            {
                Main.Warn($"Crossings: couldn't queue scene {scene.name}: {e.GetBaseException().Message}");
            }
        }

        public static void OnWorldLoaded()
        {
            // The game calls this inside its own loading coroutine, and OnUnload first among its
            // unload handlers: nothing thrown here may reach it.
            try
            {
                WorldLoaded();
            }
            catch (Exception e)
            {
                Main.Error("AI engineer couldn't set up for the loaded world", e);
            }
        }

        private static void WorldLoaded()
        {
            DisposeAll();
            network = null;
            world = null;
            AssignmentSaves.Load();
            try
            {
                UI.Radio.InjectAll();
            }
            catch (Exception e)
            {
                Main.Error("Couldn't add the AI engineer radio mode", e);
            }
#if !PUBLIC_RELEASE
            Diagnostics.SelfTest.OnWorldLoaded();
#endif
            // The network and the booklet read a few seconds after loading, not at the tablet's first press
            // (the booklet only when this mod's own tablet is in use: see Prepare).
            prepareAt = Time.unscaledTime + 5f;
        }

        private static float prepareAt = -1;

        /// <summary>
        /// Once per load, when the world has settled: the network built and
        /// the booklet read, ahead of the tablet. While the Comms Tablet
        /// merges this mod, the booklet is read when the Engineers app's map
        /// is first drawn instead: the Comms Tablet reads a copy of its own
        /// for its Switches app, and a session that never opens this map
        /// should not read the booklet twice.
        /// </summary>
        private static void Prepare()
        {
            if (prepareAt < 0 || Time.unscaledTime < prepareAt)
                return;
            prepareAt = -1;
            try
            {
                if (!EnsureWorld())
                    return;
                if (CommsTabletLink.Merged)
                    Main.Log("The station booklet is read when the Engineers app's map is first opened (merged with the Comms Tablet)");
                else
                    Game.BookletReader.Get(network);
            }
            catch (Exception e)
            {
                Main.Error("Couldn't read the station booklet ahead of the tablet", e);
            }
        }

        public static void OnUnload()
        {
            AssignmentSaves.Unload();
            try
            {
                DisposeAll();
            }
            catch (Exception e)
            {
                Main.Error("AI engineer couldn't let go of its locos at unload", e);
            }
            network = null;
            world = null;
            prepareAt = -1;
            nextBuildAttempt = 0f;
            try
            {
                BookletRenderer.ResetForUnload();
                BookletReader.Reset();
                UI.Tablet.TabletMap.ResetForUnload();
                UI.Tablet.TabletUi.ResetForUnload();
                UI.Tablet.TabletPages.ResetForUnload();
                Dispatch.ResetForUnload();
                SortRun.ResetForUnload();
                Session.CarProtection.ResetForUnload();
                Service.ResetForUnload();
            }
            catch (Exception e)
            {
                Main.Error("AI engineer couldn't reset cached state at unload", e);
            }
        }

        private static void DisposeAll()
        {
            foreach (var s in sessions)
            {
                try
                {
                    MultiplayerGate.KeepTrain(s.Loco, false, ref s.TrainHeld);
                    s.Dispose();
                }
                catch (Exception e)
                {
                    Main.Error($"Couldn't let go of {s.Name}", e);
                }
            }
            traffic.Reset();
            sessions.Clear();
            schedule.Active.Clear();
            schedule.Invalidate();
        }

        private static bool EnsureWorld()
        {
            if (world != null)
                return true;
            if (!WorldStreamingInit.IsLoaded || RailTrackRegistryBase.Instance == null || Time.unscaledTime < nextBuildAttempt)
                return false;
            try
            {
                network = Network.Build(Mathf.Clamp(Main.Settings.YardTrackCapKmh, 5, 120));
                world = new World(network);
                return true;
            }
            catch (Exception e)
            {
                // Not again every frame: once in a while, in case the world was still settling.
                nextBuildAttempt = Time.unscaledTime + 15f;
                Main.Error("Couldn't read the track network", e);
                network = null;
                world = null;
                return false;
            }
        }

        private static float nextGateNotice;

        /// <summary>Seconds between looks at an engineer with nothing to do.</summary>
        private const float IdleInterval = 1f;

        /// <summary>The session for a loco, made if asked; null for a car that isn't a loco, or on a multiplayer client.</summary>
        public static Session SessionFor(TrainCar loco, bool create)
        {
            if (loco == null || !loco.IsLoco)
                return null;
            // Orders require current authority even when a previous driver left a cached crew.
            // Read-only callers can still inspect its history after a handover.
            if (create && !MultiplayerGate.MayDriveLoco(loco))
            {
                // Before anything is touched: handing a client's loco jobs would uncouple cars at once.
                if (Time.unscaledTime > nextGateNotice)
                    Main.Notify($"AI engineer: {MultiplayerGate.Refusal}.");
                nextGateNotice = Time.unscaledTime + 10f;
                return null;
            }
            foreach (var s in sessions)
            {
                if (s.Loco == loco)
                    return s;
            }
            if (!create || World == null)
                return null;
            var session = new Session(loco, world, NewSettings())
            {
                NextTick = Time.time,
            };
            sessions.Add(session);
            schedule.Invalidate();
            return session;
        }

        // A whistle helper follows the player and owns no route or switches.
        internal static bool OwnsRoute(EngineerMode mode) => mode != EngineerMode.Off && mode != EngineerMode.Helper;

        /// <summary>Whether a driving engineer on this train precludes a conductor.</summary>
        public static bool EngineerOn(Trainset set)
        {
            if (set == null)
                return false;
            foreach (var s in sessions)
            {
                if (s.Loco != null && s.Loco.trainset == set && OwnsRoute(s.Engineer.Mode))
                    return true;
            }
            return false;
        }

        /// <summary>Another locomotive in <paramref name="loco"/>'s MU group that is already acting as a helper; null if none.</summary>
        public static TrainCar MuHelperFor(TrainCar loco)
        {
            if (loco == null)
                return null;
            for (var i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s.Loco != null && s.Loco != loco && s.Helper != null && MultipleUnitLink.AreLinked(loco, s.Loco))
                    return s.Loco;
            }
            return null;
        }

        /// <summary>The loco an engineer would drive for a car: the car itself, or its consist's first loco.</summary>
        public static TrainCar LocoOf(TrainCar car)
        {
            if (car == null)
                return null;
            if (car.IsLoco)
                return car;
            var set = car.trainset;
            if (set != null && set.locoIndices.Count > 0)
                return set.cars[set.locoIndices[0]];
            return null;
        }

        public static EngineerSettings NewSettings()
        {
            var s = Main.Settings;
            return new EngineerSettings
            {
                // An emptied field in the mod's settings page reads as 0: nothing here may be.
                MaxSpeed = Mathf.Clamp(s.MaxSpeedKmh, 5, 120) / 3.6,
                YardSpeed = Mathf.Clamp(s.YardSpeedKmh, 3, 30) / 3.6,
                CarGap = Mathf.Clamp(s.CarGap, 2, 50),
                RelineConductorSwitches = s.RelineConductorSwitches,
                TrainBraking = new BrakingModel(Math.Max(0.05, s.TrainDeceleration), 4),
                LightBraking = new BrakingModel(Math.Max(0.05, s.LightDeceleration), 1.5),
                SlowAirBraking = new BrakingModel(Math.Max(0.03, s.SlowAirDeceleration), 10),
            };
        }

        private void Update()
        {
#if !PUBLIC_RELEASE
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            try
            {
                if (!updating)
                {
                    updating = true;
#if !PUBLIC_RELEASE
                    Main.Log($"host running; self-test {(Diagnostics.SelfTest.Requested ? "requested" : "not requested")} (mod folder {Main.Mod.Path})");
#else
                    Main.Log($"host running (mod folder {Main.Mod.Path})");
#endif
                }
                if (Main.Settings.TabletKey.Down() && Time.timeScale > 0)
                    Main.Notify(Held.EngineerTablet.Requested());
#if !PUBLIC_RELEASE
                Diagnostics.SelfTest.TickMenu();
#endif
                Prepare();
                if (network != null && network.Crossings != null && network.Crossings.HasPending)
                    network.Crossings.DrainPendingScenes(Time.frameCount);
#if !PUBLIC_RELEASE
                var drawing = SettingsDrawer.DrawForTest > 0;
                if (drawer != null && drawer.enabled != drawing)
                    drawer.enabled = drawing;
#endif
                // Realistic Firing injectors of locos let go of, still being shut (a count check when none).
                SteamCrew.StepShutting(Time.time);
                if (sessions.Count == 0)
                    return;
                Run(Time.time);
            }
            catch (Exception e)
            {
                Main.Error("Engineer update failed", e);
            }
#if !PUBLIC_RELEASE
            finally
            {
                var elapsed = ElapsedMs(started);
                SlowestUpdateMs = Math.Max(SlowestUpdateMs, elapsed);
                UpdateMs += elapsed;
                Updates++;
            }
#endif
        }

#if !PUBLIC_RELEASE
        private static double ElapsedMs(long started) =>
            (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
#endif

        private void Run(float now)
        {
            var active = schedule.Active;
            if (schedule.BeginReview(now))
            {
                for (var i = sessions.Count - 1; i >= 0; i--)
                {
                    var s = sessions[i];
                    if (s.Loco == null)
                    {
                        sessions.RemoveAt(i);
                        s.Dispose();
                        continue;
                    }
                    // A crew that stopped working while off the active list lets go of its DvMp hold here.
                    if (s.TrainHeld && s.Engineer.Mode == EngineerMode.Off && !s.ConductorWorking)
                        MultiplayerGate.KeepTrain(s.Loco, false, ref s.TrainHeld);
                    if (schedule.Needed(now, s.Engineer.Mode != EngineerMode.Off || s.ConductorWorking, s.Idle, s.NextTick, s.WhistleActive))
                        active.Add(s);
                }
            }

            if (active.Count == 0)
                return;
            var needsScan = false;
            var anyOn = false;
            for (var i = active.Count - 1; i >= 0; i--)
            {
                var s = active[i];
                if (s.Loco == null)
                {
                    active.RemoveAt(i);
                    schedule.Invalidate();
                    continue;
                }
                // A helper must hear even a short blast. Keep a final signal playing through a stop.
                s.Helper?.Listen(now);
                if (s.WhistleActive)
                    s.TickWhistle(now);
                var working = s.Engineer.Mode != EngineerMode.Off || s.ConductorWorking;
                // Under DvMp a working crew keeps its train on this game, and lets go once it stops working.
                MultiplayerGate.KeepTrain(s.Loco, working, ref s.TrainHeld);
                var idle = s.Idle;
                if (!schedule.Needed(now, working, idle, s.NextTick, s.WhistleActive))
                {
                    active.RemoveAt(i);
                    continue;
                }
                if (!working)
                    continue;
                anyOn = true;
                if (FrameSchedule<Session>.NeedsScan(idle, !s.Paused && s.Jobs != null, world?.Occupancy.ScanIncomplete == true))
                    needsScan = true;
            }
            if (!anyOn || world == null)
                return;
            if (needsScan && now >= nextScan)
            {
                nextScan = now + ScanInterval;
#if !PUBLIC_RELEASE
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                world.ScanCars();
#if !PUBLIC_RELEASE
                SlowestScanMs = Math.Max(SlowestScanMs, ElapsedMs(started));
                ScheduledScans++;
#endif
                traffic.Observe(active, now, world);
                // A scan is this frame's work; engineers tick on the next.
                return;
            }
            // At most two engineers a frame, round robin, each at its own rate.
            var interval = 1f / Mathf.Clamp(Main.Settings.TickRate, 1, 20);
            var budget = 2;
            for (var k = 0; k < active.Count && budget > 0; k++)
            {
                tickCursor = (tickCursor + 1) % active.Count;
                var s = active[tickCursor];
                var idle = s.Idle;
                // An idle check can discover a rolling train or a warehouse ready to resume.
                if (!idle && s.NextTick > now + interval)
                    s.NextTick = now;
                if (now < s.NextTick)
                    continue;
                // A conductor must yield even to a resting engineer on another loco.
                if (s.ConductorWorking && EngineerOn(s.Loco.trainset))
                    s.StandConductorDown("an engineer has the train");
                var conducting = s.Engineer.Mode == EngineerMode.Off;
                if (conducting && !s.ConductorWorking)
                    continue;
                s.NextTick = now + (idle ? IdleInterval : interval);
#if !PUBLIC_RELEASE
                if (idle)
                    IdleTicks++;
#endif
                budget--;
                if (conducting)
                {
                    // It looks after its own failures, and has no train to stop.
                    s.TickConductor(now);
                    continue;
                }
                try
                {
                    s.Tick(now);
                }
                catch (Exception e)
                {
                    Main.Error($"Engineer on {s.Name} failed; it stops the train and lets go", e);
                    Main.Notify($"AI engineer: {s.Name}'s engineer hit an error and has stopped the train and let go (see the mod's log).");
                    try
                    {
                        s.Stop(secure: true);
                    }
                    catch (Exception again)
                    {
                        Main.Error($"Couldn't secure {s.Name}", again);
                    }
                }
            }
        }

        private void LateUpdate()
        {
            UI.Tablet.TabletMap.PutAwayIfUnseen();
        }
    }

#if !PUBLIC_RELEASE
    /// <summary>
    /// For the self-test: the mod's settings window drawn as Unity Mod
    /// Manager draws it (<see cref="Main.DrawSettings"/>), the developer
    /// settings shown, for a few GUI passes, and any fault kept. Enabled only
    /// while asked (see <see cref="Host"/>).
    /// </summary>
    internal sealed class SettingsDrawer : MonoBehaviour
    {
        /// <summary>Set by the self-test: the GUI passes left to draw the settings in.</summary>
        internal static int DrawForTest;

        /// <summary>What the self-test's draw found: null until drawn, "" if it drew cleanly.</summary>
        internal static string Drawn;

        private void OnGUI()
        {
            if (DrawForTest <= 0)
                return;
            DrawForTest--;
            var shown = Main.Settings.ShowDeveloper;
            try
            {
                Main.Settings.ShowDeveloper = true;
                GUILayout.BeginArea(new Rect(20, 20, 1000, 900));
                Main.DrawSettings(Main.Mod);
                GUILayout.EndArea();
                Drawn = Drawn ?? "";
            }
            catch (ExitGUIException)
            {
            }
            catch (Exception e)
            {
                Drawn = e.ToString();
            }
            finally
            {
                Main.Settings.ShowDeveloper = shown;
            }
        }
    }
#endif
}
