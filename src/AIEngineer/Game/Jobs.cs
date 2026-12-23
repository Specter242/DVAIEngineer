using System;
using System.Collections.Generic;
using DV.Logic.Job;
using DV.ThingTypes;
using DV.Utils;

namespace AIEngineer.Game
{
    /// <summary>One move of a job's current step: its cars, and the track they go to.</summary>
    internal sealed class JobLeg
    {
        public readonly List<TrainCar> Cars = new List<TrainCar>();

        /// <summary>The destination's network track; -1 when it isn't on the network.</summary>
        public int ToTrack = -1;

        public string ToName;
        public string FromName;

        /// <summary>Every car already stands on the destination track.</summary>
        public bool There;

        /// <summary>The job's last move: done only with its cars coupled together and a hand brake on.</summary>
        public bool Last;
    }

    /// <summary>A job (a waybill) as the dispatcher shows it and the engineer works it: the moves of its current step.</summary>
    internal sealed class JobView
    {
        public Job Job;
        public string Id;
        public string Kind;
        public readonly List<JobLeg> Legs = new List<JobLeg>();

        /// <summary>Why the engineer can't work it now (the warehouse machine's turn, nothing left to move); null if it can.</summary>
        public string Blocked;

        public PassengerStop Platform;
        public string SuspendedAt;

        /// <summary>When its step is the warehouse machine's: the track its cars are loaded or unloaded on ("FF-B1L"); else null.</summary>
        public string Warehouse;
        public readonly List<WarehouseTask> MachineTasks = new List<WarehouseTask>();
        public bool CanAssign => SuspendedAt == null && (Blocked == null || Warehouse != null);

        /// <summary>Every move of its step is made, and the game hasn't yet counted it done.</summary>
        public bool Settling;

        /// <summary>The game counts every step of it done: only its booklet is left to turn in.</summary>
        public bool Delivered;

        public int Cars
        {
            get
            {
                var n = 0;
                foreach (var leg in Legs)
                    n += leg.Cars.Count;
                return n;
            }
        }

        /// <summary>"4 cars, MF-B3S to HB-F2L", or several moves in brief.</summary>
        public string Summary
        {
            get
            {
                if (Legs.Count == 0)
                    return "";
                if (Platform != null)
                    return $"{Cars} coach{(Cars == 1 ? "" : "es")} · {Platform.Activity} at {Platform.Leg.ToName}";
                var to = new HashSet<string>();
                var from = new HashSet<string>();
                foreach (var leg in Legs)
                {
                    to.Add(leg.ToName);
                    from.Add(leg.FromName);
                }
                var cars = Cars;
                return $"{cars} car{(cars == 1 ? "" : "s")}, {string.Join("/", from)} to {string.Join("/", to)}";
            }
        }
    }

    /// <summary>
    /// The player's jobs, read from the game: the ones taken (their
    /// booklets), each down to the transport moves of the step it is on.
    /// A job is a tree of tasks; a sequence works its first task not done,
    /// a parallel all of them, and a transport task names its cars and
    /// their start and destination tracks.
    /// </summary>
    internal static class Jobs
    {
        /// <summary>The jobs the player has taken, by ID.</summary>
        public static List<Job> Taken()
        {
            var list = new List<Job>();
            var manager = SingletonBehaviour<JobsManager>.Instance;
            if (manager == null)
                return list;
            foreach (var job in manager.currentJobs)
            {
                if (job != null && job.State == JobState.InProgress)
                    list.Add(job);
            }
            list.Sort((a, b) => string.CompareOrdinal(a.ID, b.ID));
            return list;
        }

        public static JobView Read(World world, Job job)
        {
            var view = new JobView { Job = job, Id = job.ID, Kind = Kind(job.jobType) };
            var leaves = new List<Task>();
            foreach (var task in job.tasks)
                Current(task, leaves);
            var registry = SingletonBehaviour<TrainCarRegistry>.Instance;
            if (leaves.Exists(PassengerStop.Recognizes))
            {
                if (leaves.Count != 1)
                    view.Blocked = "its passenger stop has other tasks in parallel";
                else
                    PassengerStop.Read(world, view, (WarehouseTask)leaves[0], registry);
                return view;
            }
            foreach (var task in leaves)
            {
                if (task.InstanceTaskType == TaskType.Warehouse)
                {
                    if (task is WarehouseTask work)
                    {
                        view.MachineTasks.Add(work);
                        foreach (var car in work.cars)
                        {
                            if (view.SuspendedAt != null)
                                break;
                            if (car != null && (registry == null || !registry.logicCarToTrainCar.TryGetValue(car, out var live) || live == null))
                                view.SuspendedAt = PersistentJobs.StationOf(car.carGuid);
                        }
                    }
                    var machine = task.GetTaskData();
                    var loading = machine.warehouseTaskType == WarehouseTaskType.Loading;
                    view.Warehouse = Name(machine.destinationTrack);
                    view.Blocked = $"its cars wait to be {(loading ? "loaded" : "unloaded")} at the warehouse machine on {view.Warehouse}";
                    continue;
                }
                if (task.InstanceTaskType != TaskType.Transport)
                {
                    // Unknown tasks must never be mistaken for completed moves.
                    view.Blocked = "its next task isn't one the engineer can do (not a move of cars)";
                    continue;
                }
                var data = task.GetTaskData();
                var leg = new JobLeg
                {
                    FromName = Name(data.startTrack),
                    ToName = Name(data.destinationTrack),
                    Last = task.IsLastTask,
                };
                var rail = data.destinationTrack?.RailTrack();
                if (rail != null && world.Network.TryGetTrack(rail, out var index))
                    leg.ToTrack = index;
                var there = true;
                foreach (var car in data.cars ?? new List<Car>())
                {
                    if (car == null || registry == null || !registry.logicCarToTrainCar.TryGetValue(car, out var trainCar) || trainCar == null)
                    {
                        view.SuspendedAt = view.SuspendedAt ?? PersistentJobs.StationOf(car?.carGuid);
                        view.Blocked = view.SuspendedAt == null ? "a car of it isn't on the map"
                            : $"cars suspended at {view.SuspendedAt}";
                        continue;
                    }
                    leg.Cars.Add(trainCar);
                    if (car.CurrentTrack != data.destinationTrack)
                        there = false;
                }
                leg.There = there && leg.Cars.Count > 0;
                if (leg.ToTrack < 0)
                    view.Blocked = $"its destination {leg.ToName} isn't on the network";
                view.Legs.Add(leg);
            }
            if (view.Legs.Count == 0 && view.Blocked == null)
            {
                view.Blocked = "nothing left to move: turn in its booklet";
                view.Delivered = true;
            }
            else if (view.Blocked == null && view.Legs.TrueForAll(l => l.There))
            {
                view.Blocked = "its cars are on their track already";
                view.Settling = true;
            }
            return view;
        }

        // ActivateExternally would also service other jobs and special deliveries on the track.
        // Use the same per-car operation as the controller, restricted to this job's ready tasks.
        internal static string WorkMachine(JobView view)
        {
            if (!Main.Settings.WorkWarehouses || view.Job.State != JobState.InProgress)
                return null;
            var registry = SingletonBehaviour<TrainCarRegistry>.Instance;
            if (registry == null)
                return null;
            foreach (var task in view.MachineTasks)
            {
                var machine = task.warehouseMachine;
                if (!task.readyForMachine || task.state == TaskState.Done || machine == null)
                    continue;
                var controller = WarehouseMachineController.allControllers.Find(c => c != null && c.warehouseMachine == machine);
                if (controller == null || controller.LoadOrUnloadOngoing)
                    continue;
                if (!task.cars.TrueForAll(c => c.CurrentTrack == machine.WarehouseTrack &&
                    registry.logicCarToTrainCar.TryGetValue(c, out var car) && car != null &&
                    !car.derailed && car.GetAbsSpeed() < 0.1f))
                    continue;
                var ready = machine.GetCurrentLoadUnloadData(task.warehouseTaskType);
                if (!ready.Exists(row => row.id == view.Id && row.tasksAvailableToProcess?.Contains(task) == true))
                    continue;
                var load = task.warehouseTaskType == WarehouseTaskType.Loading;
                var moved = load ? machine.LoadOneCarOfTask(task) : machine.UnloadOneCarOfTask(task);
                if (moved != null)
                    return $"{(load ? "Loading" : "Unloading")} {moved.ID} on {view.Warehouse} for {view.Id}";
            }
            return null;
        }

        /// <summary>The tasks being worked now: a sequence's first not done, every one of a parallel's, the leaves themselves.</summary>
        internal static void Current(Task task, List<Task> into)
        {
            if (task == null || task.state == TaskState.Done)
                return;
            switch (task.InstanceTaskType)
            {
                case TaskType.Sequential:
                    foreach (var t in task.GetTaskData().nestedTasks)
                    {
                        if (t != null && t.state != TaskState.Done)
                        {
                            Current(t, into);
                            return;
                        }
                    }
                    return;
                case TaskType.Parallel:
                    foreach (var t in task.GetTaskData().nestedTasks)
                        Current(t, into);
                    return;
                default:
                    into.Add(task);
                    return;
            }
        }

        private static string Name(Track track)
        {
            try
            {
                return track?.ID != null ? track.ID.FullDisplayID : "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static string Kind(JobType type)
        {
            switch (type)
            {
                case JobType.Transport:
                    return "Freight haul";
                case JobType.EmptyHaul:
                    return "Logistical haul";
                case JobType.ShuntingLoad:
                    return "Shunting load";
                case JobType.ShuntingUnload:
                    return "Shunting unload";
                case JobType.ComplexTransport:
                    return "Freight haul";
                default:
                    return type.ToString();
            }
        }
    }
}
