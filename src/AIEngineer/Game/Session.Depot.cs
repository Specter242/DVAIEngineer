using System;
using System.Collections.Generic;
using AIEngineer.Core.Driving;
using DV.Logic.Job;
using DV.ThingTypes;

namespace AIEngineer.Game
{
    internal sealed partial class Session
    {
        internal DepotPolicy Depot { get; private set; }
        internal string DepotStatus { get; private set; }
        private float nextDepotReview;
        private bool depotStuckTold;
        private readonly List<(int Track, double Offset)> depotNear = new List<(int, double)>();

        /// <summary>How near its territory's tracks a loco on duty may stand between jobs, m: a set-out leaves it out on the ladder.</summary>
        private const float DepotReach = 300;

        internal string ArmDepot(DepotPolicy policy)
        {
            if (!MultiplayerGate.SinglePlayer)
                return "Depot duty requires single player. Multiplayer booklets may belong to another player.";
            if (policy == null || policy.Permissions == DepotWork.None)
                return "Choose permitted work.";
            if (Loco == null || Loco.trainset == null || Loco.derailed || Unsupported != null
                || Dispatch.Unrestored(Loco) || !Controls.Usable || PlayerAtControls())
                return "Use a restored locomotive with no player or remote at its controls.";
            if (assignment != null || Paused || Helper != null || ConductorWorking || Engineer.Queue.Count > 0
                || (Engineer.Mode != EngineerMode.Off && Engineer.Mode != EngineerMode.Waypoints)
                || !(Loco.GetAbsSpeed() < Engineer.StandingSpeed))
                return "Stop the locomotive and finish its current work first.";
            foreach (var saved in AssignmentSaves.Pending)
                if (saved.Loco == Loco.CarGUID)
                    return "Restore or discard this locomotive's saved orders first.";
            if (!InDepot(policy, arming: true))
                return "Use a light engine in the chosen territory, with no other crew on its train.";
            Depot = policy;
            nextDepotReview = 0;
            depotStuckTold = false;
            DepotStatus = "Waiting for accepted work";
            Engineer.SetWaypoints();
            Host.Wake(this);
            RecordEvent($"Depot duty {policy.Territory}: {policy.Permissions}");
            return null;
        }

        internal void EndDepot()
        {
            if (Depot == null)
                return;
            Depot = null;
            DepotStatus = null;
            RecordEvent("Depot duty ended");
        }

        private bool InDepot(DepotPolicy policy, bool arming)
        {
            var set = Loco.trainset;
            if (set == null || set.locoIndices.Count != 1 || !IndependentLocomotive())
                return false;
            foreach (var car in set.cars)
                if (car == null || car.derailed || !RidesWithLoco(car))
                    return false;
            var location = Loco.logicCar?.CurrentTrack?.ID;
            if (location != null && !location.IsGeneric())
                return policy.Includes(Dispatch.YardKey(location, out _));
            // It starts duty on a yard track. After a job it stands wherever the set-out left it.
            if (arming)
                return false;
            depotNear.Clear();
            world.Network.FindTracksNear(Dispatch.MapPosition(Loco), DepotReach, depotNear);
            foreach (var near in depotNear)
            {
                TrackID id;
                try
                {
                    id = world.Network.Tracks[near.Track].LogicTrack()?.ID;
                }
                catch (Exception)
                {
                    // An odd track (Mapify's) has none.
                    continue;
                }
                if (id != null && !id.IsGeneric() && policy.Includes(Dispatch.YardKey(id, out _)))
                    return true;
            }
            return false;
        }

        // Called by the existing slow idle tick, never from a per-frame listener.
        private void ReviewDepot(float now)
        {
            if (!MultiplayerGate.SinglePlayer)
            {
                EndDepot();
                Main.Notify($"AI engineer: {Name} ended depot duty. Automatic job selection requires single player.");
                return;
            }
            if (now < nextDepotReview || assignment != null || Paused || Helper != null || ConductorWorking
                || Engineer.Mode != EngineerMode.Waypoints || Engineer.Queue.Count != 0 || !standing
                || !State.OnTrack || !State.CanMove || !MultiplayerGate.MayDrive)
                return;
            nextDepotReview = now + 10;
            try
            {
                if (PlayerAtControls())
                {
                    DepotStatus = "Waiting for you to leave its train";
                    return;
                }
                if (!InDepot(Depot, arming: false))
                {
                    DepotStatus = "Needs a free light engine in territory";
                    if (!depotStuckTold)
                        Main.Notify($"AI engineer: {Name} can't take depot work: it must be a light engine in {Depot.Territory}.");
                    depotStuckTold = true;
                    return;
                }
                depotStuckTold = false;
                // Taken also returns an empty list when no manager is loaded.
                // That is not evidence that stopped tickets have left the book.
                if (DV.Utils.SingletonBehaviour<JobsManager>.Instance == null)
                    return;
                var accepted = global::AIEngineer.Game.Jobs.Taken();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var job in accepted)
                    ids.Add(job.ID);
                world.DepotClaims.Retain(ids);
                DepotStatus = "Waiting for accepted work";
                foreach (var job in accepted)
                {
                    JobView view;
                    try
                    {
                        if (!MatchesDepot(job))
                            continue;
                        view = global::AIEngineer.Game.Jobs.Read(world, job);
                        if (view.Blocked != null || view.Cars == 0 || JobRun.Unworkable(Loco, view) != null)
                            continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (!world.DepotClaims.TryReserve(view.Id, job.State == JobState.InProgress,
                        JobRun.ReservedElsewhere(this, view.Id)))
                        continue;
                    var run = JobRun.Start(this, world, new List<JobView> { view }, true, Arrival.BackFirst, out var problems);
                    if (run == null)
                    {
                        world.DepotClaims.Rejected(view.Id);
                        DepotStatus = problems.Count != 0 ? problems[0] : "Waiting for a usable job";
                        if (world.Occupancy.ScanIncomplete)
                            return;
                        continue;
                    }
                    // Begin can finish a run synchronously and end duty.
                    if (Depot == null || Jobs != run)
                        return;
                    DepotStatus = $"Assigned {view.Id}";
                    Main.Notify($"AI engineer: {Name} on depot duty is working {view.Id}.");
                    return;
                }
            }
            catch (Exception e)
            {
                EndDepot();
                Main.Warn($"{Name}: depot duty suspended: {e.GetBaseException().Message}");
                Main.Notify($"AI engineer: {Name} ended depot duty. Check its orders.");
            }
        }

        private bool MatchesDepot(Job job)
        {
            foreach (var saved in AssignmentSaves.Pending)
            {
                if (saved.Current != null && Array.Exists(saved.Current, t => t?.Id == job.ID)
                    || saved.Following != null && Array.Exists(saved.Following, t => t?.Id == job.ID))
                    return false;
            }
            if (job.GetType() != typeof(Job) || job.State != JobState.InProgress || job.tasks == null)
                return false;
            var shunt = job.jobType == JobType.ShuntingLoad || job.jobType == JobType.ShuntingUnload;
            if (!shunt && job.jobType != JobType.Transport && job.jobType != JobType.EmptyHaul
                && job.jobType != JobType.ComplexTransport)
                return false;
            var yards = new List<string>();
            var interchange = false;
            var transport = false;
            foreach (var task in job.tasks)
                if (!ReadTask(task, 0))
                    return false;
            return transport && Depot.Allows(yards, shunt, interchange);

            bool Add(Track track)
            {
                var yard = DepotPolicy.Yard(track?.ID?.FullID, out var added);
                if (yard == null)
                    return false;
                yards.Add(yard);
                interchange |= added;
                return true;
            }

            bool ReadTask(Task task, int depth)
            {
                if (task == null || depth > 16)
                    return false;
                var type = task.GetType();
                if (type == typeof(SequentialTasks) || type == typeof(ParallelTasks))
                {
                    var children = task.GetTaskData().nestedTasks;
                    if (children == null || children.Count == 0)
                        return false;
                    foreach (var child in children)
                        if (!ReadTask(child, depth + 1))
                            return false;
                    return true;
                }
                if (type != typeof(TransportTask) && type != typeof(WarehouseTask))
                    return false;
                var data = task.GetTaskData();
                if (data.cars == null || data.cars.Count == 0 || !Add(data.destinationTrack))
                    return false;
                foreach (var car in data.cars)
                    if (car == null || !Add(car.CurrentTrack))
                        return false;
                if (type == typeof(WarehouseTask))
                    return shunt;
                transport = true;
                return Add(data.startTrack);
            }
        }
    }
}
