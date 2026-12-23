using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using DV.Logic.Job;
using DV.ThingTypes;
using DV.Utils;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace AIEngineer.Game
{
    internal static class PersistentJobs
    {
        private static bool looked;
        private static FieldInfo suspendedByStation;
        private static FieldInfo suspendedCars;
        private static FieldInfo resuming;
        private static FieldInfo suspending;
        private static MethodInfo resume;

        /// <summary>Whether Persistent Jobs is loaded and its far-car suspension can be read.</summary>
        public static bool Present
        {
            get
            {
                Look();
                return suspendedByStation != null && resume != null;
            }
        }

        private static void Look()
        {
            if (looked)
                return;
            looked = true;
            try
            {
                var type = Type.GetType("PersistentJobsMod.Optimization.FarCarOpt, PersistentJobsMod", false);
                if (type == null)
                    return;
                const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                suspendedByStation = type.GetField("StationIDtoSuspendedCarGUID", any);
                suspendedCars = type.GetField("SuspendedCarObjects", any);
                resuming = type.GetField("ResumeCoroRunning", any);
                suspending = type.GetField("SuspendCoroRunning", any);
                resume = type.GetMethod("ResumeCarsInStation", any, null, new[] { typeof(string), typeof(Action<bool>) }, null);
                Main.Log(Present
                    ? "Persistent Jobs found: cars it suspends far from the player are brought back for an engineer's order"
                    : "Persistent Jobs found, but not its far-car suspension (another version?): an engineer may find a far yard empty");
            }
            catch (Exception e)
            {
                Main.Warn($"Persistent Jobs couldn't be read: {e.GetBaseException().Message}");
                suspendedByStation = null;
                resume = null;
            }
        }

        // Look up the actual suspended car, not the job's origin. A cut
        // may have been moved to another station before the handover.
        internal static string StationOf(string guid)
        {
            if (string.IsNullOrEmpty(guid) || !Present)
                return null;
            try
            {
                if (suspendedByStation.GetValue(null) is IDictionary stations)
                    foreach (DictionaryEntry station in stations)
                        if (station.Value is IEnumerable cars)
                            foreach (var car in cars)
                                if (guid.Equals(car))
                                    return station.Key as string;
            }
            catch (Exception)
            {
                // An unavailable or changing index is not proof of suspension.
            }
            return null;
        }

        /// <summary>Whether Persistent Jobs holds cars of <paramref name="yardId"/> suspended now.</summary>
        public static bool Suspended(string yardId)
        {
            if (string.IsNullOrEmpty(yardId) || !Present)
                return false;
            try
            {
                if (!(suspendedByStation.GetValue(null) is IDictionary map))
                    return false;
                var key = yardId.Trim().ToUpperInvariant();
                return map.Contains(key) && map[key] is ICollection cars && cars.Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Fills <paramref name="tracks"/> with the network's tracks that cars suspended at
        /// <paramref name="yardId"/> stood on, from their save data (a bogie's track is its place
        /// in the game's ordered list). False if they can't be read: they could then be anywhere in the yard.
        /// </summary>
        public static bool SuspendedTracks(string yardId, Network network, HashSet<int> tracks)
        {
            tracks.Clear();
            if (string.IsNullOrEmpty(yardId) || !Present || suspendedCars == null)
                return false;
            try
            {
                var ordered = SingletonBehaviour<RailTrackRegistryBase>.Instance.OrderedRailtracks;
                if (ordered == null || !(suspendedCars.GetValue(null) is IDictionary cars) || !(suspendedByStation.GetValue(null) is IDictionary map)
                    || !(map[yardId.Trim().ToUpperInvariant()] is IEnumerable guids))
                    return false;
                foreach (var guid in guids)
                {
                    if (!(cars[guid] is JObject car))
                        return false;
                    foreach (var key in BogieTracks)
                    {
                        var at = (int?)car[key] ?? -1;
                        if (at < 0 || at >= ordered.Length)
                            return false;
                        if (ordered[at] != null && network.TryGetTrack(ordered[at], out var track))
                            tracks.Add(track);
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static readonly string[] BogieTracks = { "bog1TrackChildInd", "bog2TrackChildInd" };

        // Returning a car to the pool clears its live cargo. Until Persistent Jobs
        // replaces the task's car, that empty shell is not proof of unloading.
        [HarmonyPatch(typeof(WarehouseTask), nameof(WarehouseTask.UpdateTaskState))]
        private static class SuspendedUnload
        {
            private static IDictionary saved;

            private static bool Prefix(WarehouseTask __instance, ref TaskState __result)
            {
                if (__instance.warehouseTaskType != WarehouseTaskType.Unloading ||
                    __instance.state == TaskState.Done || !Present || suspendedCars == null)
                    return true;
                if (saved == null)
                    saved = suspendedCars.GetValue(null) as IDictionary;
                if (saved == null || saved.Count == 0)
                    return true;
                foreach (var car in __instance.cars)
                {
                    if (car == null || car.carGuid == null || !saved.Contains(car.carGuid))
                        continue;
                    __result = __instance.state;
                    return false;
                }
                return true;
            }
        }

        /// <summary>Whether it is suspending or bringing back cars right now.</summary>
        public static bool Busy
        {
            get
            {
                if (!Present)
                    return false;
                try
                {
                    return (resuming?.GetValue(null) is bool r && r) || (suspending?.GetValue(null) is bool s && s);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>Asks Persistent Jobs to bring back the cars it suspended at <paramref name="yardId"/>.</summary>
        public static bool Resume(string yardId)
        {
            if (string.IsNullOrEmpty(yardId) || !Present)
                return false;
            try
            {
                return resume.Invoke(null, new object[] { yardId, null }) is bool started && started;
            }
            catch (Exception e)
            {
                Main.Warn($"Persistent Jobs wouldn't bring back the cars at {yardId}: {e.GetBaseException().Message}");
                return false;
            }
        }
    }
}
