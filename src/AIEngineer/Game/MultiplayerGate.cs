using System;
using System.Reflection;
using AIEngineer.Core.Multiplayer;

namespace AIEngineer.Game
{
    /// <summary>
    /// Whether this game may run engineers: always alone, and only on the
    /// host in a Multiplayer session (the host simulates every train, and
    /// the Multiplayer mod shares the controls and switches the engineer
    /// sets). In a Multiplayer Rewrite (DvMp) session whoever drives a train
    /// simulates it, so an engineer runs on the game that simulates its loco
    /// (<see cref="MayDriveLoco"/>): DvMp shares that game's controls and
    /// switches the same way. Read by reflection, so the mod needs neither
    /// mod's assembly.
    /// </summary>
    internal static class MultiplayerGate
    {
        private static bool looked;
        private static bool apiFound;
        private static bool warned;
        private static Func<bool> mayDrive;
        private static Func<bool> disconnected;

        // A host may drive, but the shared job list doesn't identify local booklets.
        internal static bool SinglePlayer
        {
            get
            {
                try
                {
                    if (!looked)
                        Look();
                    if (UnderDvMp)
                        return false;
                    return !apiFound || disconnected?.Invoke() == true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
        private static Func<bool> dvmpInSession;
        private static Func<TrainCar, bool> dvmpSimulatedHere;
        private static Func<TrainCar, bool> dvmpHold;
        private static Func<TrainCar, bool> dvmpRelease;

        /// <summary>
        /// Under DvMp, keeps a working engineer's train on this game (DvMp's hold): a stopped
        /// train nobody drives would otherwise go back to the host, and the engineer with it.
        /// <paramref name="held"/> is the caller's record of what it last asked for.
        /// </summary>
        public static void KeepTrain(TrainCar loco, bool keep, ref bool held)
        {
            if (loco == null)
                return;
            try
            {
                if (keep)
                {
                    // A sent hold is a request the host may refuse: asked again while the train has not come here.
                    if (!UnderDvMp || !HoldRequest.AskNow(true, held, dvmpSimulatedHere(loco), UnityEngine.Time.realtimeSinceStartup, LastAsked(loco)))
                        return;
                    if (dvmpHold != null && dvmpHold(loco))
                    {
                        held = true;
                        lastAsked[loco.GetInstanceID()] = UnityEngine.Time.realtimeSinceStartup;
                    }
                    return;
                }
                if (!held)
                    return;
                lastAsked.Remove(loco.GetInstanceID());
                if (dvmpRelease != null)
                    dvmpRelease(loco);
                held = false;
            }
            catch (Exception e)
            {
                held = false;
                Main.Warn($"DvMp hold on {loco.ID} couldn't be {(keep ? "set" : "ended")}: {e.GetBaseException().Message}");
            }
        }

        private static readonly System.Collections.Generic.Dictionary<int, float> lastAsked = new System.Collections.Generic.Dictionary<int, float>();

        private static float LastAsked(TrainCar loco) => lastAsked.TryGetValue(loco.GetInstanceID(), out var t) ? t : float.NegativeInfinity;

        /// <summary>In a DvMp session: engineers go with the game simulating their loco.</summary>
        private static bool UnderDvMp
        {
            get
            {
                if (!looked)
                    Look();
                return dvmpInSession != null && dvmpInSession();
            }
        }

        /// <summary>Whether this game may run an engineer on <paramref name="loco"/> now.</summary>
        public static bool MayDriveLoco(TrainCar loco)
        {
            try
            {
                if (UnderDvMp)
                    return loco != null && dvmpSimulatedHere(loco);
            }
            catch (Exception e)
            {
                if (!warned)
                {
                    warned = true;
                    Main.Warn($"DvMp state couldn't be read; engineers disabled until it can: {e.GetBaseException().Message}");
                }
                return false;
            }
            return MayDrive;
        }

        /// <summary>Why an engineer can't run on a loco here, for the player.</summary>
        public static string Refusal => UnderDvMp
            ? "another player's game runs this train in multiplayer; its engineer runs there"
            : "only the host runs engineers in multiplayer";

        /// <summary>Whether this game may hand out engineer's tablets (items): alone, as Multiplayer's host, or anyone under DvMp, whose items are shared.</summary>
        public static bool MayGiveItems => UnderDvMp || MayDrive;

        public static bool MayDrive
        {
            get
            {
                try
                {
                    if (!looked)
                        Look();
                    // Under DvMp any player may run engineers, each on the locos its game simulates.
                    if (dvmpInSession != null && dvmpInSession())
                        return true;
                    if (!apiFound)
                        return true;
                    return mayDrive != null && mayDrive();
                }
                catch (Exception e)
                {
                    if (!warned)
                    {
                        warned = true;
                        Main.Warn($"Multiplayer state couldn't be read; engineers disabled until it can: {e.GetBaseException().Message}");
                    }
                    return !apiFound;
                }
            }
        }

        private static void Look()
        {
            looked = true;
            LookForDvMp();
            Type api = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                api = assembly.GetType("MPAPI.MultiplayerAPI", false);
                if (api != null)
                    break;
            }
            if (api == null)
                return;
            apiFound = true;
            var instance = api.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            var iface = instance?.PropertyType;
            var getInstance = instance?.GetGetMethod();
            var getConnected = iface?.GetProperty("IsConnected")?.GetGetMethod();
            var getHost = iface?.GetProperty("IsHost")?.GetGetMethod();
            if (iface == null || iface.IsValueType || getInstance == null || getConnected == null || getHost == null
                || getConnected.ReturnType != typeof(bool) || getHost.ReturnType != typeof(bool))
            {
                if (!warned)
                {
                    warned = true;
                    Main.Warn("Multiplayer API found, but its host flags didn't match; engineers disabled for safety");
                }
                return;
            }
            var bind = typeof(MultiplayerGate).GetMethod(nameof(Bind), BindingFlags.NonPublic | BindingFlags.Static)?.MakeGenericMethod(iface);
            mayDrive = (Func<bool>)bind?.Invoke(null, new object[] { getInstance, getConnected, getHost });
        }

        /// <summary>DvMp.Api's <c>DvMpApi.InSession</c> and <c>IsSimulatedHere(TrainCar)</c>, if DvMp is loaded.</summary>
        private static void LookForDvMp()
        {
            Type api = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                api = assembly.GetType("DvMp.Api.DvMpApi", false);
                if (api != null)
                    break;
            }
            if (api == null)
                return;
            var inSession = api.GetProperty("InSession", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
            var simulated = api.GetMethod("IsSimulatedHere", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(TrainCar) }, null);
            if (inSession == null || simulated == null || inSession.ReturnType != typeof(bool) || simulated.ReturnType != typeof(bool))
            {
                // Fail closed: in a session nothing may drive until the API matches.
                Main.Warn("DvMp API found, but its session members didn't match; engineers disabled in DvMp sessions");
                dvmpInSession = () => true;
                dvmpSimulatedHere = _ => false;
                return;
            }
            dvmpInSession = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), inSession);
            dvmpSimulatedHere = (Func<TrainCar, bool>)Delegate.CreateDelegate(typeof(Func<TrainCar, bool>), simulated);
            // Holds came with DvMp.Api 1's train holds; without them engineers still run, and a
            // stopped train may go back to the host.
            var hold = api.GetMethod("HoldTrain", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(TrainCar) }, null);
            var release = api.GetMethod("ReleaseTrain", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(TrainCar) }, null);
            if (hold != null && release != null && hold.ReturnType == typeof(bool) && release.ReturnType == typeof(bool))
            {
                dvmpHold = (Func<TrainCar, bool>)Delegate.CreateDelegate(typeof(Func<TrainCar, bool>), hold);
                dvmpRelease = (Func<TrainCar, bool>)Delegate.CreateDelegate(typeof(Func<TrainCar, bool>), release);
            }
        }

        private static Func<bool> Bind<TApi>(MethodInfo getInstance, MethodInfo getConnected, MethodInfo getHost) where TApi : class
        {
            var instance = (Func<TApi>)Delegate.CreateDelegate(typeof(Func<TApi>), getInstance);
            var connected = (Func<TApi, bool>)Delegate.CreateDelegate(typeof(Func<TApi, bool>), getConnected);
            var host = (Func<TApi, bool>)Delegate.CreateDelegate(typeof(Func<TApi, bool>), getHost);
            disconnected = () =>
            {
                var api = instance();
                return api != null && !connected(api);
            };
            return () =>
            {
                var api = instance();
                return api == null || !connected(api) || host(api);
            };
        }
    }
}
