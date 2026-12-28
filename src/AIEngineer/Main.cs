using System;
using DV.UI;
using DV.UIFramework;
using DV.Utils;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Object = UnityEngine.Object;

namespace AIEngineer
{
    /// <summary>
    /// Unity Mod Manager entry. It reads tracks, cars, and switches, works
    /// the locos through the game's own control overrider, and throws
    /// switches through Junction.Switch, which the Multiplayer mod already
    /// shares. Patches add the radio mode and guard suspended unload tasks.
    /// </summary>
    public static class Main
    {
        /// <summary>Optional read-only dispatch link for Railroad Contracts. Call on the game thread.</summary>
        public static string JobCrew(string jobId)
        {
            if (string.IsNullOrEmpty(jobId) || Host.Instance == null)
                return null;
            foreach (var session in Host.Sessions)
            {
                var run = session.Jobs;
                if (session.Loco == null || run == null)
                    continue;
                if (run.Has(jobId))
                    return session.Name + " · " + run.Status;
                if (run.Queued(jobId))
                    return session.Name + " · Queued";
            }
            return null;
        }

        private static bool notifyWarned;

        public static UnityModManager.ModEntry Mod { get; private set; }

        public static Settings Settings { get; private set; }

        /// <summary>
        /// True only while <see cref="DrawSettings"/> draws this mod's own
        /// settings window: the Comms Tablet's Settings app reads the same
        /// fields with this false, so the window-only rows (the developer
        /// settings) never show there.
        /// </summary>
        internal static bool InSettingsWindow { get; set; }

        /// <summary>
        /// The mod's settings window in Unity Mod Manager: the Draw fields,
        /// then, under the developer settings once shown, the helper's
        /// whistle timings (not in the public release).
        /// </summary>
        internal static void DrawSettings(UnityModManager.ModEntry entry)
        {
            InSettingsWindow = true;
            try
            {
                Settings.Draw(entry);
#if !PUBLIC_RELEASE
                if (Settings.DeveloperShown)
                    UI.WhistleMenu.Draw(Settings);
#endif
            }
            finally
            {
                InSettingsWindow = false;
            }
        }

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            Mod = modEntry;
            Settings = UnityModManager.ModSettings.Load<Settings>(modEntry);
            var moved = Settings.MoveOldKeys();
#if !PUBLIC_RELEASE
            moved |= Settings.MoveOldWhistle();
#endif
            if (moved)
                Settings.Save(modEntry);
            modEntry.OnGUI = DrawSettings;
            modEntry.OnSaveGUI = entry => Settings.Save(entry);
            WorldStreamingInit.LoadingFinished += Host.OnWorldLoaded;
            UnloadWatcher.UnloadRequested += Host.OnUnload;
            var harmony = new Harmony(modEntry.Info.Id);
            foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Main).Assembly))
            {
                if (!type.IsDefined(typeof(HarmonyPatch), inherit: true))
                    continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    Error($"Couldn't apply Harmony patch {type.FullName}", e);
                }
            }
            var host = new GameObject("AIEngineer");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<Host>();
#if !PUBLIC_RELEASE
            LoadDvMpTest(modEntry);
#endif
            Log($"loaded {modEntry.Info.Version}");
            return true;
        }

#if !PUBLIC_RELEASE
        /// <summary>
        /// The two-player test for DvMp's harness (src/AIEngineer.DvMpTest), when it lies beside the mod and DvMp is
        /// installed: an assembly of its own, as one type here needing DvMp.Api would fail the mod without DvMp. Loaded
        /// from its bytes, so its reference to this assembly binds to the one already loaded.
        /// </summary>
        private static void LoadDvMpTest(UnityModManager.ModEntry modEntry)
        {
            var path = System.IO.Path.Combine(modEntry.Path, "AIEngineer.DvMpTest.dll");
            if (!System.IO.File.Exists(path) || UnityModManager.FindMod("DvMp") == null)
                return;
            try
            {
                System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(path));
                Log("DvMp two-player test loaded");
            }
            catch (Exception e)
            {
                Error("Couldn't load the DvMp two-player test", e);
            }
        }
#endif

        public static void Log(string message) => Mod?.Logger.Log(message);

        public static void Warn(string message) => Mod?.Logger.Warning(message);

        public static void Error(string message, Exception e) => Mod?.Logger.Error($"{message}: {e}");

        /// <summary>Shows a line in the game's notification area, as the autosave notice does.</summary>
#if !PUBLIC_RELEASE
        /// <summary>The last notification shown (the self-test's).</summary>
        internal static string LastNotified;
#endif

        public static void Notify(string text)
        {
#if !PUBLIC_RELEASE
            LastNotified = text;
#endif
            Log(text);
            if (!Settings.ShowNotifications)
                return;
            try
            {
                var canvas = SingletonBehaviour<ACanvasController<CanvasController.ElementType>>.Instance;
                canvas?.NotificationManager?.ShowNotification(text, null, 5f, clearExisting: false, localize: false);
            }
            catch (Exception e)
            {
                if (!notifyWarned)
                    Warn($"game notifications unavailable ({e.GetBaseException().Message}); messages go to the log");
                notifyWarned = true;
            }
        }
    }
}
