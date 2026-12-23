using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using DV.ThingTypes;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>Read-only estimate for a selection on the active jobs page.</summary>
    internal sealed class JobPreview
    {
        /// <summary>What to show: while the same selection is checked again, its last answer.</summary>
        public string[] Lines => earlier ?? lines;
        public int Accepted { get; private set; }
        public bool Computing => computing && earlier == null;

        private string[] lines, earlier;
        private bool computing;

        private static JobPreview current;
        private static Task<string[]> worker;
        private World world;
        private TrainCar loco;
        private Trainset train;
        private int carCount;
        private JobView[] selection;
        private bool[] active;
        private bool paused;
        private Helper helper;
        private EngineerMode? mode;
        private float expires;
        private JobRun jobs;
        private SortRun sort;
        private int orders;
        private string then;
        private bool incomplete;

        // Keep at most one search in flight, even across rapid selection changes.
        // A discarded search owns only a frozen request and never publishes itself.
        public static void Clear() => current = null;

        public static JobPreview Get(World world, TrainCar loco, IReadOnlyList<JobView> selected)
        {
            var session = Host.SessionFor(loco, false);
            var same = current != null && current.Matches(world, loco, session, selected);
            if (same && (current.computing || Time.unscaledTime < current.expires))
            {
                if (current.computing && worker.IsCompleted)
                {
                    current.lines = current.lines.Take(current.lines.Length - 1).Concat(worker.Result).ToArray();
                    current.earlier = null;
                    current.computing = false;
                    current.expires = Time.unscaledTime + 10f;
                }
                return current;
            }
            var next = new JobPreview();
            if (worker != null && !worker.IsCompleted)
            {
                current = null;
                next.computing = true;
                next.lines = new[] { "Waiting for the previous route check..." };
                return next;
            }
            // With every engineer idle nothing else keeps the cars' places current.
            world?.ScanCars();
            var lines = new List<string>();
            next.world = world;
            next.loco = loco;
            next.train = loco != null ? loco.trainset : null;
            next.carCount = next.train?.cars.Count ?? 0;
            next.selection = selected.ToArray();
            // Views refer to the same mutable jobs after abandonment. Snapshot eligibility by value.
            next.active = selected.Select(JobRun.Active).ToArray();
            next.paused = session?.Paused == true;
            next.helper = session?.Helper;
            next.mode = session?.Engineer.Mode;
            next.jobs = session?.Jobs;
            next.sort = session?.Sort;
            next.then = next.jobs?.ThenIds;
            next.orders = session?.Engineer.Queue.Count ?? 0;
            next.incomplete = world == null || world.Occupancy.ScanIncomplete;
            next.expires = Time.unscaledTime + 10f;
            try
            {
                var usable = new List<JobView>();
                foreach (var view in selected)
                {
                    var why = JobRun.Unworkable(loco, view, usable.Count != 0, usable.FirstOrDefault()?.Platform != null);
                    if (why != null)
                        lines.Add($"Skipped {view.Id}: {why}");
                    else
                        usable.Add(view);
                }
                next.Accepted = usable.Count;
                if (usable.Count > 0)
                {
                    next.DescribeReplacement(session, lines);
                    var request = JobRun.PreviewRequest(world, loco, usable, lines);
                    if (request != null)
                    {
                        lines.Add("Checking routes...");
                        worker = Search(request);
                        next.computing = true;
                    }
                }
            }
            catch (Exception e)
            {
                lines.Add($"Preview unavailable ({e.GetType().Name}). Recheck the selection.");
            }
            next.lines = lines.ToArray();
            // Checked again every few seconds: the page being read stays up until the new answer is in.
            if (same && next.computing)
                next.earlier = current.lines;
            return current = next;
        }

        private bool Matches(World w, TrainCar car, Session session, IReadOnlyList<JobView> views)
        {
            if (world != w || car != loco || car == null || train != car.trainset || carCount != (train?.cars.Count ?? 0)
                || selection.Length != views.Count
                || paused != (session?.Paused == true) || helper != session?.Helper || mode != session?.Engineer.Mode
                || jobs != session?.Jobs || sort != session?.Sort || then != jobs?.ThenIds
                || orders != (session?.Engineer.Queue.Count ?? 0) || incomplete != (w == null || w.Occupancy.ScanIncomplete))
                return false;
            for (var i = 0; i < views.Count; i++)
            {
                var a = selection[i];
                var b = views[i];
                if (active[i] != JobRun.Active(b) || a.Job != b.Job || a.Platform?.Task != b.Platform?.Task || a.Blocked != b.Blocked || a.Warehouse != b.Warehouse || a.Legs.Count != b.Legs.Count)
                    return false;
                for (var j = 0; j < a.Legs.Count; j++)
                {
                    var x = a.Legs[j];
                    var y = b.Legs[j];
                    if (x.ToTrack != y.ToTrack || x.FromName != y.FromName || x.There != y.There || !x.Cars.SequenceEqual(y.Cars))
                        return false;
                }
            }
            return true;
        }

        private void DescribeReplacement(Session session, List<string> lines)
        {
            if (session?.Paused == true)
                lines.Add("Engineer on hold. Resume to start work.");
            if (jobs != null)
                lines.Add("Do it now replaces jobs " + jobs.Ids + (then == null ? "" : " and queued jobs " + then));
            if (sort != null)
                lines.Add($"Do it now stops sorting {sort.YardName}. Cannot queue behind sorting.");
            if (orders > 0)
                lines.Add($"Do it now clears {orders} orders.");
            if (session?.Helper != null)
                lines.Add("Taking jobs ends helper duty.");
            if (session != null && (session.Engineer.Mode == EngineerMode.Road || session.Engineer.Mode == EngineerMode.Yard))
                lines.Add($"Taking jobs ends the {session.Engineer.Mode} move.");
        }

        // Separate closure: never capture a session, a TrainCar or the preview cache.
        private static Task<string[]> Search(JobStepRequest request) => Task.Run(() =>
        {
            try
            {
                var plan = JobStep.Plan(request).Plan;
                var rows = new List<string>();
                foreach (var problem in plan.Problems)
                    rows.Add("Warning: " + problem);
                foreach (var pickup in plan.Pickups)
                {
                    foreach (var through in pickup.Through)
                        rows.Add("Couple through " + request.Cuts[through.Cut].Label);
                    var cut = request.Cuts[pickup.Cut];
                    rows.Add($"Trip {pickup.Trip + 1}: pick up {cut.Label}");
                    var leave = cut.Destinations.Length - pickup.Keep;
                    if (leave > 0)
                        rows.Add($"Uncouple {leave} beyond the job cars.");
                    if (pickup.Riders > 0)
                        rows.Add($"Return {pickup.Riders} extra cars after delivery.");
                }
                foreach (var track in plan.Drops)
                    rows.Add("Set out and uncouple at " + request.TrackName(track));
                if (plan.Pickups.Count > 0 || plan.Drops.Count > 0)
                    rows.Add(FirstApproach(request, plan));
                else
                    rows.Add("No moves found for this step.");
                return rows.ToArray();
            }
            catch (Exception e)
            {
                return new[] { $"Route estimate unavailable ({e.GetType().Name})." };
            }
        });

        private static string FirstApproach(JobStepRequest request, JobPlan plan)
        {
            var w = request.World;
            var state = request.Train;
            List<WaypointGoal> goals;
            if (plan.Pickups.Count > 0)
            {
                var pickup = plan.Pickups[0];
                var meet = pickup.Through.Count > 0 ? pickup.Through[0] : new CutRef(pickup.Cut, pickup.End);
                goals = OrderGoals.CoupleOnward(w.Graph, state, request.Cuts[meet.Cut].Ends[meet.End], w.SelectedBranch);
            }
            else
            {
                var track = plan.Drops[0];
                // The live set-out may couple to and shove a standing cut. An ordinary
                // full-track route search cannot decide whether that move is feasible.
                if (w.Occupancy.IsStanding(track, 0, w.Graph.Length(track), state.Owner))
                    return "First approach: occupied destination. The crew will check room to set out or shove on arrival.";
                goals = OrderGoals.OnTrack(w.Graph, track, state.Length);
            }
            Route best = null;
            var cost = double.PositiveInfinity;
            foreach (var goal in goals)
            {
                var query = JobStep.Request(w, w.SelectedBranch, state, goal);
                var route = w.Router.Find(query, out _);
                if (route == null || route.Cost(query) >= cost)
                    continue;
                best = route;
                cost = route.Cost(query);
            }
            return best == null ? "No route found for the first approach."
                : $"First approach (Do it now): ~{best.Length:F0} m, {best.Reversals} reversals.";
        }
    }

    internal sealed partial class JobRun
    {
        // Read the view's current step without accepting jobs, claiming cars, scanning
        // live occupancy, changing the engineer or running a warehouse machine.
        internal static JobStepRequest PreviewRequest(World world, TrainCar loco, List<JobView> views, List<string> lines)
        {
            var set = loco.trainset;
            if (world == null || set == null || !set.cars.Contains(loco))
            {
                lines.Add("Train position unavailable.");
                return null;
            }
            var service = views.Find(v => v.Platform != null);
            if (service != null)
            {
                // The freight planner would cut the coaches off: a passenger train is worked stop by stop.
                lines.Add($"{service.Id}: {service.Summary}");
                lines.Add("The coaches stay with the engine through every stop.");
                return null;
            }
            var run = new JobRun(world, views.Select(v => v.Job).ToList(), Arrival.Any, false) { jobs = views };
            run.CollectTargets(loco);
            foreach (var view in views)
            {
                if (view.Warehouse != null)
                    lines.Add($"{view.Id}: wait for warehouse work at {view.Warehouse}.");
            }
            if (run.destination.Count == 0)
            {
                lines.Add("No cars to move in this step.");
                return null;
            }
            var targets = run.destination.Keys;
            var length = targets.Sum(c => (double)c.InterCouplerDistance);
            var mass = targets.All(c => c.massController != null)
                ? $"{targets.Sum(c => (double)c.massController.TotalMass) / 1000:F1} t" : "mass unknown";
            lines.Add($"Job cars to move: {targets.Count}, {length:F0} m, {mass}");
            foreach (var group in targets.GroupBy(c => run.destination[c]))
            {
                var need = group.Sum(c => (double)c.InterCouplerDistance);
                var track = group.Key;
                lines.Add($"{group.Count()} to {run.Name(track)}");
                var problem = run.DeliveryProblem(set.id, track, need);
                if (problem != null)
                    lines.Add($"Warning: {problem}");
            }
            var index = set.cars.IndexOf(loco);
            var farA = index >= set.cars.Count - 1 - index;
            var other = farA ? set.cars.Skip(index + 1) : set.cars.Take(index);
            var dropOther = other.Any() && other.All(c => TrackOf(c, out _) && !CarTypes.IsAnyLocomotiveOrTender(c.carLivery) && !c.IsCaboose);
            if (dropOther)
                lines.Add($"First uncouple {other.Count()} on the loco's other side.");
            var far = FarToNear(loco);
            var off = far.TakeWhile(c => !run.destination.ContainsKey(c)).Count();
            if (off > 0)
                lines.Add($"May uncouple {off} from the far end first.");
            if (off > 0 || dropOther)
            {
                foreach (var view in views)
                {
                    foreach (var leg in view.Legs.Where(l => !l.There && l.ToTrack >= 0))
                        lines.Add($"{view.Id}: {leg.FromName} to {leg.ToName}");
                }
                lines.Add("Route depends on initial uncoupling. Recheck after the train changes.");
                return null;
            }
            var state = new TrainState
            {
                Owner = set.id,
                CarCount = set.cars.Count,
                PowerCars = set.cars.Count(Session.IsPower),
                LocoEnd = farA ? ConsistEnd.B : ConsistEnd.A,
                Length = set.cars.Sum(c => (double)c.InterCouplerDistance),
            };
            if (set.cars.Any(c => c.derailed) || !world.TryPlace(set.GetEndmost(true), out state.EndA, out state.OutwardA)
                || !world.TryPlace(set.GetEndmost(false), out state.EndB, out state.OutwardB))
            {
                lines.Add("Cannot place the train on the network.");
                return null;
            }
            if (world.Occupancy.ScanIncomplete)
                lines.Add("Car scan incomplete. Obstacles may be missing.");
            var book = new CutBook(run, loco);
            foreach (var cut in targets.Select(c => c.trainset).Distinct())
            {
                if (cut != set && (cut == null || book.Add(cut) < 0))
                    lines.Add("Warning: cannot locate a pickup on the network.");
            }
            var count = book.Cuts.Count;
            for (var i = 0; i < count; i++)
                book.FindWays(i, state);
            foreach (var cut in book.Cuts)
            {
                if (cut.Home >= 0)
                    run.trackNames[cut.Home] = run.Name(cut.Home);
            }
            var aboard = new List<int>();
            foreach (var car in far)
            {
                if (run.destination.TryGetValue(car, out var dest))
                    aboard.Add(dest);
                else if (TrackOf(car, out var home))
                {
                    run.trackNames[home] = run.Name(home);
                    aboard.Add(JobPlanner.RiderCode(home));
                }
                else
                    aboard.Add(-1);
            }
            return new JobStepRequest
            {
                World = world.Freeze(),
                Train = state,
                Start = far.Count == 0 && world.TryPlace(loco.frontCoupler, out var lp, out _)
                    ? new TrainPose(lp, null) : farA ? new TrainPose(state.EndA, state.OutwardA) : new TrainPose(state.EndB, state.OutwardB),
                Cuts = book.Cuts,
                JobCuts = count,
                InTrain = aboard,
                TrackName = PreviewNames(run.trackNames),
            };
        }

        // A lambda in PreviewRequest could share a closure with the live run.
        private static Func<int, string> PreviewNames(Dictionary<int, string> names) =>
            t => names.TryGetValue(t, out var name) ? name : $"track {t}";
    }
}
