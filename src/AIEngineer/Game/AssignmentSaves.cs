using System;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using DV.Logic.Job;
using DV.ThingTypes;
using DV.Utils;
using Newtonsoft.Json;

namespace AIEngineer.Game
{
    /// <summary>Only player intent goes into the game save. No live session is
    /// created on load, and nothing in a draft can drive or reserve a switch.</summary>
    internal static class AssignmentSaves
    {
        internal const string Key = "DVAIEngineer.Assignments";
        private static readonly List<Draft> pending = new List<Draft>();
        internal static IReadOnlyList<Draft> Pending => pending;
        private static SaveGameManager manager;
        private static Session restoring;

        // New commands supersede old intent on acceptance, even if the player
        // then takes over and the engineer is off at the next save. During
        // restore, keep the draft until every staged order succeeds.
        internal static void Accepted(Session session)
        {
            if (pending.Count == 0 || session.Loco == null || session.Loco.logicCar == null)
                return;
            Supersede(pending, session.Loco.CarGUID, session == restoring);
        }

        private static void Supersede(List<Draft> work, string loco, bool staging)
        {
            if (!staging && !string.IsNullOrEmpty(loco))
                work.RemoveAll(d => d.Loco == loco);
        }

        internal sealed class Sheet
        {
            public int Version;
            public List<Draft> Work;
        }

        internal sealed class Draft
        {
            public string Loco, Name, Map;
            public string[] Cars;
            public bool Held, PlayerFires;
            public double Speed, YardSpeed, Gap;
            public List<Order> Before = new List<Order>(), Later = new List<Order>();
            public Ticket[] Current, Following;
            public Arrival Facing;
            public string Yard;
            public Rail[] Bowl;
            public SortMode Mode;
            public string Blocked;
            [JsonIgnore] public string Problem;
            [JsonIgnore] public string Review;
            [JsonIgnore] public bool BulkEligible => !Held && Problem == null && Blocked == null && Review == null;
            private int OrderCount => Before.Count + Later.Count;
            [JsonIgnore] public string Summary => Blocked ?? (Yard != null ? $"Sort {Yard} {SortRun.ModeLabel(Mode)}"
                : Current != null ? "Jobs " + string.Join(", ", Current.Concat(Following).Select(t => t.Id))
                : Before.FirstOrDefault()?.Label ?? "Waypoint") + $" · {OrderCount} order{(OrderCount == 1 ? "" : "s")}";
        }

        internal sealed class Ticket
        {
            public string Id;
            public string[] Cars;
        }

        internal sealed class Order
        {
            public string Label;
            public WaypointAction Action;
            public Arrival Arrival;
            public bool Required, Handbrakes, Track, DeadEnd;
            public int Count;
            public int? Preferred;
            public int? KeepCars;
            public double Wait;
            public WaitKind? Condition;
            public Rail Clearance;
            public string[] Pickup;
            public Rail[] Goals;
        }

        internal sealed class Rail
        {
            public string Name, Instead;
            public double X, Z, Length, Offset;
            public TrackDirection? Arrive;

            internal static Rail At(World world, WaypointGoal goal)
            {
                var index = goal.Position.Track;
                var point = world.Network.MapPointAt(new TrackPosition(index, 0));
                return new Rail { Name = world.Network.Describe(index), X = point.x, Z = point.y,
                    Length = world.Graph.Length(index), Offset = goal.Position.Offset,
                    Arrive = goal.Arrive, Instead = goal.Instead };
            }

            // The graph's indices are local to a load.
            internal WaypointGoal Resolve(World world)
            {
                var found = -1;
                for (var i = 0; i < world.Network.Tracks.Length; i++)
                {
                    if (!(Math.Abs(world.Graph.Length(i) - Length) < 0.1))
                        continue;
                    var point = world.Network.MapPointAt(new TrackPosition(i, 0));
                    if (!(Math.Abs(point.x - X) < 0.1 && Math.Abs(point.y - Z) < 0.1) || world.Network.Describe(i) != Name)
                        continue;
                    Require(found < 0, "Ambiguous destination track");
                    found = i;
                }
                Require(found >= 0 && Offset >= 0 && Offset <= world.Graph.Length(found)
                    && (!Arrive.HasValue || Enum.IsDefined(typeof(TrackDirection), Arrive.Value)), "Destination track changed");
                return new WaypointGoal(new TrackPosition(found, Offset), Arrive, Instead);
            }
        }

        internal static void Unload()
        {
            if (manager != null)
                manager.OnInternalDataUpdate -= Save;
            manager = null;
            pending.Clear();
        }

        internal static void Load()
        {
            Unload();
            try
            {
                manager = SingletonBehaviour<SaveGameManager>.Instance;
                if (manager == null || manager.data == null)
                    return;
                // If a newer version wrote the sheet, leave it untouched.
                pending.AddRange(Read(manager.data));
                manager.OnInternalDataUpdate += Save;
            }
            catch (Exception e) { Main.Warn($"Saved engineers unavailable: {e.Message}"); }
        }

        internal static List<Draft> Read(SaveGameData data)
        {
            var json = data.GetString(Key);
            if (string.IsNullOrEmpty(json))
                return new List<Draft>();
            var sheet = JsonConvert.DeserializeObject<Sheet>(json,
                new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None, MaxDepth = 16 });
            Require((sheet?.Version == 1 || sheet?.Version == 2 || sheet?.Version == 3) && sheet.Work != null, "Unsupported saved assignments");
            var seen = new HashSet<string>();
            foreach (var d in sheet.Work)
            {
                Require(!string.IsNullOrEmpty(d?.Loco) && seen.Add(d.Loco), "Invalid saved locomotive");
                if (d.Before == null || d.Later == null || (d.Current != null && (d.Following == null
                    || d.Current.Concat(d.Following).Any(t => t == null))))
                    d.Blocked = "Damaged assignment";
                if (d.Blocked != null)
                    continue;
                foreach (var order in d.Before.Concat(d.Later))
                {
                    if (order == null || !ValidOrder(order))
                    {
                        d.Blocked = "Damaged order or wait";
                        break;
                    }
                    if (d.Review == null && order.Condition.HasValue && OrderWait.NeedsReview(order.Condition.Value))
                        d.Review = "Manual release required: wait " + order.Label;
                }
            }
            return sheet.Work;
        }

        internal static void Write(SaveGameData data, List<Draft> work)
        {
            if (work.Count == 0)
                data.RemoveData(Key);
            else
            {
                // A v1 reader cannot safely interpret a wait's sentinel position.
                var waits = work.Any(d => d.Before?.Any(o => o?.Condition != null) == true
                    || d.Later?.Any(o => o?.Condition != null) == true);
                // Older readers would silently take the whole cut.
                var partialPickup = work.Any(d => d.Before?.Any(o => o?.KeepCars != null) == true
                    || d.Later?.Any(o => o?.KeepCars != null) == true);
                data.SetString(Key, JsonConvert.SerializeObject(new Sheet { Version = partialPickup ? 3 : waits ? 2 : 1, Work = work }));
            }
        }

        private static void Save(SaveGameData data)
        {
            if (!MultiplayerGate.MayDrive)
                return;
            try
            {
                var work = new List<Draft>(pending);
                foreach (var s in Host.Sessions)
                {
                    if (s == restoring || s.Loco == null || s.Loco.logicCar == null || s.Engineer.Mode == EngineerMode.Off)
                        continue;
                    var id = s.Loco.CarGUID;
                    work.RemoveAll(d => d.Loco == id);
                    if (s.Rescuing || s.Engineer.Mode != EngineerMode.Waypoints || string.IsNullOrEmpty(id)
                        || (s.ActiveOrders == null && s.Engineer.Queue.Count == 0) || (!s.CanPause && !s.Paused))
                        continue;
                    var draft = new Draft { Loco = id, Name = s.Name };
                    try { Capture(s, draft); }
                    catch (Exception e) { draft.Blocked = e.Message; }
                    if (draft.Blocked == null && draft.Current == null && draft.Yard == null && draft.Before.Count == 0)
                        continue;
                    work.Add(draft);
                }
                Write(data, work);
            }
            catch (Exception e) { Main.Error("Could not save engineer assignments", e); }
        }

        private static string Map => SingletonBehaviour<RailTrackRegistryBase>.Instance.TracksHash;

        private static string[] Ids(IEnumerable<TrainCar> cars)
        {
            var ids = cars.Select(c => c == null || c.logicCar == null || c.derailed ? null : c.CarGUID).ToArray();
            Require(ids.Length > 0 && !ids.Any(string.IsNullOrEmpty) && ids.Distinct().Count() == ids.Length,
                "Cars missing or off the rails");
            return ids;
        }

        /// <summary>
        /// Whether the cars standing coupled now are the saved ones in the saved order: 1 listed
        /// the same way round, -1 listed from the other end (the game couples a loaded train up
        /// afresh, and may list it either way), 0 not the same cars.
        /// </summary>
        private static int Match(string[] saved, string[] live) => saved == null || live == null ? 0
            : live.SequenceEqual(saved) ? 1 : live.Reverse().SequenceEqual(saved) ? -1 : 0;

        private static bool SameTrain(Draft d, string[] live)
        {
            var match = Match(d.Cars, live);
            // As many cars either side of the loco: which side it sets out from goes by the list's order.
            return live.Contains(d.Loco) && (match > 0 || match < 0
                && (live.Length == 1 || 2 * Array.IndexOf(live, d.Loco) != live.Length - 1 || !GoesByAnEnd(d)));
        }

        // A delivered job's cars not yet uncoupled: kept, so that it isn't resumed over them (ResolveJobs).
        private static string[] StillOn(Job job, string[] train)
        {
            var cars = JobRun.CarsOf(job.tasks, true).Select(c => c?.carGuid).Where(id => id != null).Distinct()
                .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            return cars.Any(train.Contains) ? cars : new string[0];
        }

        /// <summary>Whether any of it depends on which end of the train is which: anything but waits and plain stops.</summary>
        private static bool GoesByAnEnd(Draft d) => d.Current != null || d.Yard != null
            || d.Before.Concat(d.Later).Any(o => o.Action != WaypointAction.Stop || o.Arrival != Arrival.Any);

        private static string[] JobCars(Job job) => JobRun.UnfinishedCars(job.tasks)
            .Select(c => c?.carGuid).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToArray();

        private static Ticket[] Tickets(IEnumerable<Job> jobs, string[] train) => jobs.Where(j => j.State == JobState.InProgress)
            .Select(j => new Ticket { Id = j.ID, Cars = JobCars(j) is var left && left.Length > 0 ? left : StillOn(j, train) })
            // Delivered, waiting only for its booklet to be turned in: no work left to bring back.
            .Where(t => t.Cars.Length > 0).ToArray();

        private static void Capture(Session s, Draft d)
        {
            var world = Host.World;
            d.Map = Map;
            d.Held = s.Paused;
            IEnumerable<TrainCar> cars = d.Held ? (IEnumerable<TrainCar>)s.CarsAtHold : s.Loco.trainset.cars;
            d.Cars = Ids(cars);
            var settings = s.Engineer.Settings;
            d.Speed = settings.MaxSpeed;
            d.YardSpeed = settings.YardSpeed;
            d.Gap = settings.CarGap;
            d.PlayerFires = s.Steam?.PlayerFires == true;
            if (s.Jobs != null)
            {
                var rider = s.Jobs.RiderSaveProblem(cars);
                Require(rider == null, rider);
                d.Current = Tickets(s.Jobs.CurrentJobs, d.Cars);
                d.Following = Tickets(s.Jobs.FollowingJobs, d.Cars);
                d.Facing = s.Jobs.Facing;
            }
            if (s.Sort != null)
            {
                d.Yard = s.Sort.YardName;
                d.Bowl = s.Sort.Bowl.Tracks.Select(t => Rail.At(world, new WaypointGoal(new TrackPosition(t.Track, 0)))).ToArray();
                d.Mode = s.Sort.Mode;
            }
            var run = s.ActiveOrders;
            foreach (var w in s.Engineer.Queue)
            {
                if (run?.Owns(w) == true)
                    continue;
                var destination = run == null || run.Precedes(w) ? d.Before : d.Later;
                if (w.WaitCondition != null)
                {
                    destination.Add(CaptureWait(world, w));
                    continue;
                }
                Require((w != s.Engineer.Queue[0] || s.Engineer.CanRestoreQueue) && !w.Here && w.CutCount == null
                    && w.CutAfterCoupling == null && (!w.KeepCars.HasValue || w.PickupOwner.HasValue)
                    && (w.GoalsFor == null || w.PickupOwner.HasValue), "Physical action in progress. Reissue the order");
                var o = new Order { Label = w.Label, Action = w.Action, Arrival = w.Arrival, Required = w.ArrivalRequired,
                    Count = w.CarCount, Handbrakes = w.SetHandbrakes, Track = w.GoalsForLength != null, DeadEnd = w.IntoDeadEnd,
                    Wait = w.WaitSeconds, Goals = w.Goals.Select(g => Rail.At(world, g)).ToArray() };
                if (w.PickupOwner.HasValue)
                {
                    var set = Trainset.allSets.SingleOrDefault(t => t != null && t.id == w.PickupOwner.Value);
                    Require(set != null, "Pickup cars missing");
                    o.Pickup = Ids(set.cars);
                    o.Preferred = w.PreferredPickupEnd;
                    o.KeepCars = w.KeepCars;
                }
                destination.Add(o);
            }
            if (d.Current != null && d.Current.Length == 0 && d.Following.Length == 0)
            {
                d.Current = d.Following = null;
                JoinOrders(d.Before, d.Later);
            }
        }

        /// <summary>With no run left between them, the orders before it and after it are one queue.</summary>
        private static void JoinOrders<T>(List<T> before, List<T> later)
        {
            before.AddRange(later);
            later.Clear();
        }

        private static Order CaptureWait(World world, Waypoint w)
        {
            Require(w.Here && w.Action == WaypointAction.Stop && w.Outcome == OrderOutcome.None,
                "Cannot save a wait with a physical action");
            var wait = w.WaitCondition;
            // Save the original duration. Elapsed time and a pending release are
            // deliberately discarded so a load never shortens an unfinished wait.
            var order = new Order { Label = wait.Message, Condition = wait.Kind, Wait = w.WaitSeconds };
            if (wait.Kind == WaitKind.Clearance)
            {
                Require(wait.ClearanceTrack >= 0 && wait.ClearanceTrack < world.Graph.TrackCount, "Invalid clearance track");
                order.Clearance = Rail.At(world, new WaypointGoal(new TrackPosition(wait.ClearanceTrack, 0)));
            }
            Require(ValidOrder(order), "Invalid wait");
            return order;
        }

        private static bool ValidOrder(Order o)
        {
            if (o.KeepCars.HasValue && (o.Pickup == null || o.KeepCars <= 0 || o.KeepCars > o.Pickup.Length))
                return false;
            if (!o.Condition.HasValue)
                return o.Clearance == null && o.Goals != null && o.Goals.Length > 0 && !o.Goals.Any(g => g == null)
                    && Enum.IsDefined(typeof(WaypointAction), o.Action) && Enum.IsDefined(typeof(Arrival), o.Arrival)
                    && o.Wait >= 0 && o.Wait <= 86400 && o.Count >= 0
                    && (o.Pickup == null || (o.Pickup.Length > 0 && o.Action == WaypointAction.Couple
                        && (o.Preferred == null || o.Preferred == 0 || o.Preferred == 1)));
            var kind = o.Condition.Value;
            return Enum.IsDefined(typeof(WaitKind), kind) && o.Action == WaypointAction.Stop
                && o.Goals == null && o.Pickup == null && !o.Track && !o.Preferred.HasValue
                && !string.IsNullOrWhiteSpace(o.Label)
                && (kind == WaitKind.Clearance ? o.Clearance != null && o.Clearance.Offset == 0
                    && !string.IsNullOrWhiteSpace(o.Clearance.Name) : o.Clearance == null)
                && (kind == WaitKind.Duration ? o.Wait >= 1 && o.Wait <= 86400 && o.Wait == Math.Truncate(o.Wait) : o.Wait == 0);
        }

        private static void Require(bool valid, string message)
        {
            if (!valid)
                throw new InvalidOperationException(message);
        }

        private static Waypoint RestoreOrder(World world, double length, Order o)
        {
            Require(o != null && ValidOrder(o), "Damaged order or wait");
            if (o.Condition.HasValue)
            {
                switch (o.Condition.Value)
                {
                    case WaitKind.Duration: return OrderWait.Duration((int)o.Wait).Order();
                    case WaitKind.Player: return OrderWait.Player().Order();
                    case WaitKind.Sand: return OrderWait.Sand().Order();
                    case WaitKind.Clearance:
                        var track = o.Clearance.Resolve(world).Position.Track;
                        return OrderWait.Clearance(track, world.Network.Describe(track)).Order();
                    default: return OrderWait.ForReview(o.Condition.Value, o.Label).Order();
                }
            }
            Waypoint w;
            if (o.Pickup != null)
            {
                var set = Trainset.allSets.SingleOrDefault(t => t != null && t.cars.Count > 0
                    && (IsCar(t.firstCar, o.Pickup[0]) || IsCar(t.lastCar, o.Pickup[0])));
                var match = set == null ? 0 : Match(o.Pickup, Ids(set.cars));
                Require(match != 0 && set.cars.All(c => Math.Abs(c.GetForwardSpeed()) < Engineer.StandingSpeed), "Pickup cars missing, moving or changed");
                var cut = Dispatch.Cuts(world, Dispatch.MapPosition(set.firstCar), 10, null).Find(c => c.Set == set);
                Require(cut != null, "Pickup cut unavailable");
                // Listed from its other end, the end asked for is the other one too.
                w = OrderGoals.PickUp(world.Graph, cut.Ends, set.id, match < 0 && o.Preferred.HasValue ? 1 - o.Preferred : o.Preferred, cut.EndNames,
                    world.SelectedBranchFunc, o.Arrival, o.Label);
                w.KeepCars = o.KeepCars;
            }
            else
            {
                var goals = o.Goals.Select(g => g.Resolve(world)).ToArray();
                w = o.Track ? OrderGoals.ToTrack(world.Graph, goals[0].Position.Track, length, o.Label, o.Arrival)
                    : new Waypoint(goals, o.Action) { Label = o.Label, Arrival = o.Arrival, IntoDeadEnd = o.DeadEnd };
            }
            w.Action = o.Action;
            w.ArrivalRequired = o.Required;
            w.CarCount = o.Count;
            w.SetHandbrakes = o.Handbrakes;
            w.WaitSeconds = o.Wait;
            return w;
        }

        private static bool IsCar(TrainCar car, string id) => car != null && car.logicCar != null && car.CarGUID == id;

        /// <summary>The saved jobs as they stand now, less any delivered since (or already, when saved).</summary>
        private static List<JobView> ResolveJobs(World world, TrainCar loco, Ticket[] tickets)
        {
            var taken = Jobs.Taken();
            var views = new List<JobView>();
            foreach (var t in tickets)
            {
                var job = taken.SingleOrDefault(j => j.ID == t.Id);
                Require(job != null && t.Cars != null && !t.Cars.Any(string.IsNullOrEmpty), $"Job {t.Id} is gone");
                var view = Jobs.Read(world, job);
                // Only by the game's own word. Cars on their track but uncoupled, or without a hand brake, aren't done.
                if (view.Delivered)
                {
                    // Its cars still on the train would go along with the orders after it, and undo the delivery.
                    Require(!loco.trainset.cars.Any(c => c != null && t.Cars.Contains(c.CarGUID)),
                        $"Job {t.Id} is delivered. Uncouple its cars, then discard this and give new orders");
                    continue;
                }
                Require(JobCars(job).SequenceEqual(t.Cars), $"Job {t.Id}'s cars changed");
                Require(!Host.Sessions.Any(s => s.Jobs != null && (s.Jobs.Has(t.Id)
                    || s.Jobs.FollowingJobs.Any(j => j.ID == t.Id))), $"Job {t.Id} already assigned");
                var why = JobRun.Unworkable(loco, view);
                Require(why == null, $"{t.Id}: {why}");
                views.Add(view);
            }
            return views;
        }

        internal static void Discard(Draft d) => pending.Remove(d);

        internal static bool Resume(Draft d)
        {
            if (restoring != null || !pending.Contains(d))
                return false;
            try
            {
                Require(d.Blocked == null, d.Blocked);
                var world = Host.World;
                Require(MultiplayerGate.MayDrive && world != null && CarSpawner.Instance != null, "World unavailable or not the host");
                Require(!string.IsNullOrEmpty(d.Map) && d.Map == Map, "Track network changed");
                var loco = CarSpawner.Instance.AllLocos.SingleOrDefault(c => c != null && c.logicCar != null && c.CarGUID == d.Loco);
                Require(loco != null && loco.trainset != null && !Dispatch.Unrestored(loco), "Locomotive missing or unavailable");
                Require(SameTrain(d, Ids(loco.trainset.cars)), "Train changed. Check the cars and their order");
                Require(!Host.Sessions.Any(s => s.Loco != null && s.Loco.trainset == loco.trainset
                    && (s.Engineer.Mode != EngineerMode.Off || s.ConductorWorking || s.ActiveOrders != null)), "Train already has a crew");
                Require(d.Speed >= 1 && d.Speed <= 120 / 3.6 && d.YardSpeed >= 0.8 && d.YardSpeed <= 30 / 3.6
                    && d.Gap >= 2 && d.Gap <= 50 && Enum.IsDefined(typeof(Arrival), d.Facing), "Invalid driving preferences");
                var session = Host.SessionFor(loco, true);
                Require(session != null && session.Unsupported == null, session?.Unsupported ?? "Locomotive unsupported");
                world.ScanCars();
                Require(!world.Occupancy.ScanIncomplete, "Car positions unavailable. Try again shortly");
                var state = session.Read();
                Require(state.OnTrack && Math.Abs(state.SpeedTowardA) < Engineer.StandingSpeed, "Stop the train on the rails first");
                var before = d.Before.Select(o => RestoreOrder(world, state.Length, o)).ToList();
                var later = d.Later.Select(o => RestoreOrder(world, state.Length, o)).ToList();
                List<JobView> current = null, following = null;
                SortableBowl bowl = null;
                if (d.Current != null)
                {
                    Require(d.Yard == null && d.Current.Concat(d.Following).Select(t => t.Id).Distinct().Count()
                        == d.Current.Length + d.Following.Length, "Invalid job list");
                    current = ResolveJobs(world, loco, d.Current);
                    following = ResolveJobs(world, loco, d.Following);
                    if (current.Count == 0)
                    {
                        current = following;
                        following = new List<JobView>();
                    }
                    if (current.Count == 0)
                    {
                        current = null;
                        JoinOrders(before, later);
                        Require(before.Count > 0, "Its jobs are delivered. Turn in their booklets and discard this");
                    }
                }
                else if (d.Yard != null)
                {
                    var tracks = d.Bowl.Select(t => t.Resolve(world).Position.Track).ToArray();
                    bowl = Dispatch.BowlForTrack(world.Network, tracks[0]);
                    Require(bowl != null && bowl.Name == d.Yard && Enum.IsDefined(typeof(SortMode), d.Mode)
                        && tracks.OrderBy(t => t).SequenceEqual(bowl.Tracks.Select(t => t.Track).OrderBy(t => t)), "Sort yard changed");
                    Require(!Host.Sessions.Any(s => s.Sort?.YardName == d.Yard), "Yard already being sorted");
                }
                else
                    Require(before.Count > 0 && later.Count == 0, "No orders left");

                session.StageRestoredWork();
                restoring = session;
                try
                {
                    foreach (var w in before)
                        session.GiveOrder(w, true);
                    if (current != null)
                    {
                        var run = JobRun.Start(session, world, current, true, d.Facing, out var problems);
                        Require(run != null && problems.Count == 0, string.Join(", ", problems));
                        if (following.Count > 0)
                        {
                            run = JobRun.Start(session, world, following, true, d.Facing, out problems);
                            Require(run != null && problems.Count == 0, string.Join(", ", problems));
                        }
                    }
                    if (bowl != null)
                    {
                        var run = SortRun.Start(session, world, bowl, d.Mode, true, out var problems);
                        Require(run != null && problems.Count == 0, string.Join(", ", problems));
                    }
                    foreach (var w in later)
                        session.GiveOrder(w, true);
                    var issue = session.Resume();
                    Require(issue == null, issue);
                    var settings = session.Engineer.Settings;
                    settings.MaxSpeed = d.Speed;
                    settings.YardSpeed = d.YardSpeed;
                    settings.CarGap = d.Gap;
                    if (session.Steam != null)
                        session.Steam.PlayerFires = d.PlayerFires;
                }
                catch
                {
                    session.AbandonRestoredWork();
                    throw;
                }
                finally
                {
                    restoring = null;
                }
                pending.Remove(d);
                return true;
            }
            catch (Exception e)
            {
                d.Problem = e.Message;
                Main.Warn($"Could not restore {d.Name}: {e.Message}");
                return false;
            }
        }

#if !PUBLIC_RELEASE
        internal static void ShowTestDraft(Session crew)
        {
            var draft = new Draft { Loco = crew.Loco.CarGUID, Name = crew.Name };
            Capture(crew, draft);
            pending.Add(draft);
        }

        /// <summary>The engineers' work written as the game's own save writes it, then read back as a load reads it.</summary>
        internal static void SaveAndReadBack()
        {
            Save(manager.data);
            Load();
        }

        internal static void CheckRoundTrip()
        {
            var data = new SaveGameData();
            data.SetString("World", "test");
            Require(Read(data).Count == 0, "Stock save had pending work");
            var draft = new Draft { Loco = "engine", Cars = new[] { "engine", "wagon", "van" }, Held = true,
                Current = new[] { new Ticket { Id = "job", Cars = new[] { "wagon" } } }, Following = Array.Empty<Ticket>(),
                Facing = Arrival.FrontFirst, Speed = 8, PlayerFires = true };
            var world = Host.World;
            var track = Enumerable.Range(0, world.Graph.TrackCount).First(i => world.Network.Describe(i) != "main line");
            var rail = Rail.At(world, new WaypointGoal(new TrackPosition(track, 0)));
            draft.Before.Add(new Order { Label = "first", Action = WaypointAction.Stop, Wait = 15, Goals = new[] { rail } });
            draft.Later.Add(new Order { Label = "last", Action = WaypointAction.Couple, Pickup = new[] { "cut" }, Preferred = 1, KeepCars = 1,
                Goals = new[] { rail } });
            Write(data, new List<Draft> { draft, new Draft { Loco = "other", Yard = "yard", Mode = SortMode.ByJob } });
            var loaded = SaveGameData.LoadFromString(data.GetJsonString());
            Require(loaded.GetString("World") == "test" && loaded.CustomChunks.Count == 0, "Stock reader needed the mod");
            Write(loaded, Read(loaded));
            var saved = Read(loaded);
            var d = saved[0];
            Require(saved.Count == 2 && d.Blocked == null && !d.BulkEligible && d.Held && d.PlayerFires && d.Speed == 8 && d.Facing == Arrival.FrontFirst
                && d.Current.Single().Cars.Single() == "wagon" && d.Before.Single().Wait == 15 && d.Later.Single().Preferred == 1 && d.Later.Single().KeepCars == 1
                && saved[1].Mode == SortMode.ByJob && saved[1].Yard == "yard", "Pending work changed on resave");
            Require(SameTrain(d, new[] { "engine", "wagon", "van" }) && SameTrain(d, new[] { "van", "wagon", "engine" }),
                "The same train, listed either way round, was refused");
            Require(!SameTrain(d, new[] { "engine", "wagon" }) && !SameTrain(d, new[] { "engine", "van", "wagon" })
                && !SameTrain(d, new[] { "wagon", "engine", "van" }) && !SameTrain(d, new[] { "engine", "wagon", "other" }),
                "Missing, swapped or replaced car accepted");
            var centered = new Draft { Loco = "engine", Cars = new[] { "wagon", "engine", "van" } };
            centered.Before.Add(new Order { Action = WaypointAction.Stop });
            Require(SameTrain(centered, new[] { "van", "engine", "wagon" }), "Plain stops go by neither end, yet were refused");
            centered.Later.Add(new Order { Action = WaypointAction.Couple });
            Require(SameTrain(centered, new[] { "wagon", "engine", "van" }) && !SameTrain(centered, new[] { "van", "engine", "wagon" }),
                "A loco amid its cars, listed the other way round, would set out the wrong ones");
            Supersede(saved, "engine", staging: true);
            Require(saved.Count == 2, "Restoring work discarded the draft before acceptance");
            Supersede(saved, "engine", staging: false);
            Require(saved.Count == 1 && saved[0].Loco == "other", "New work left stale intent or discarded another crew");
            CheckSavedWaits(loaded, world, track);
            Write(loaded, new List<Draft>());
            Require(loaded.GetString("World") == "test" && Read(loaded).Count == 0, "Clearing drafts touched stock data");
        }

        private static void CheckSavedWaits(SaveGameData data, World world, int track)
        {
            var timed = new Draft { Loco = "timed" };
            timed.Before.Add(CaptureWait(world, OrderWait.Duration(120).Order()));
            Require(timed.Summary.EndsWith("1 order"), "Singular saved order");
            timed.Before.Add(CaptureWait(world, OrderWait.Sand().Order()));
            timed.Before.Add(CaptureWait(world, OrderWait.Clearance(track, world.Network.Describe(track)).Order()));
            timed.Before.Add(CaptureWait(world, OrderWait.Player().Order()));

            var other = new Engineer();
            other.Enqueue(OrderWait.Player().Order());
            var external = new Draft { Loco = "external" };
            external.Before.Add(CaptureWait(world, OrderWait.AfterCrew(new Engineer(), other, "DE2-7").Order()));
            foreach (var kind in new[] { WaitKind.Loaded, WaitKind.Empty, WaitKind.Coupled })
                external.Later.Add(CaptureWait(world, OrderWait.Car(kind, "C-8", () => true).Order()));
            external.Later.Add(CaptureWait(world, OrderWait.Player().Order()));
            var broken = new Draft { Loco = "broken" };
            broken.Before.Add(new Order { Condition = WaitKind.Clearance, Label = "missing track" });
            Write(data, new List<Draft> { timed, external, broken });
            Write(data, Read(data));
            var work = Read(data);
            Require(work[0].BulkEligible && !work[1].BulkEligible && work[1].Blocked == null
                && work[1].Review.Contains("DE2-7") && !work[2].BulkEligible && work[2].Blocked != null,
                "Bulk resume accepted a damaged or dependent wait");
            var orders = work[0].Before.Select(o => RestoreOrder(world, 15, o)).ToList();
            Require(orders.All(w => w.Here && w.Action == WaypointAction.Stop)
                && orders[0].WaitCondition.Kind == WaitKind.Duration && orders[0].WaitSeconds == 120
                && orders[1].WaitCondition.Kind == WaitKind.Sand && orders[2].WaitCondition.ClearanceTrack == track
                && orders[3].WaitCondition.Kind == WaitKind.Player, "Wait order or clearance rail changed");

            var occupancy = new OccupancyIndex();
            var frozen = new FrozenWorld(world.Graph, occupancy, new Interlocking(world.Graph, occupancy), world.SelectedBranchFunc, 0);
            var train = new TrainState { Owner = 1, OnTrack = true, CanMove = true, Controls = new ControlCapabilities { HasTrainBrake = true } };
            var e = new Engineer();
            e.Enqueue(orders[0]);
            e.Tick(1, train, frozen);
            e.Tick(119, train, frozen);
            Require(orders[0].Outcome == OrderOutcome.None, "Saved delay shortened");
            e.Tick(1, train, frozen);
            Require(orders[0].Outcome == OrderOutcome.Done, "Saved delay did not restart");

            var waits = work[1].Before.Concat(work[1].Later).Select(o => RestoreOrder(world, 15, o)).ToArray();
            foreach (var w in waits)
                e.Enqueue(w);
            Require(waits.Length == 5, "Dependent waits lost following orders");
            for (var i = 0; i < 4; i++)
            {
                e.Tick(100, train, frozen);
                var wait = waits[i];
                Require(e.Queue[0] == wait && e.Reason == EngineerReason.ScheduledWait
                    && e.Status.Contains(i == 0 ? "DE2-7" : "C-8"), "Dependency bypassed or unnamed");
                var again = CaptureWait(world, wait);
                Require(again.Condition == wait.WaitCondition.Kind && again.Label == wait.WaitCondition.Message,
                    "Dependency changed on resave");
                wait.WaitCondition.Release();
                e.Tick(1, train, frozen);
                Require(wait.Outcome == OrderOutcome.Done && e.Queue[0] == waits[i + 1], "Release lost the queue");
            }
        }
#endif
    }
}
