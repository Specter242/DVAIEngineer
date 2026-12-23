using DV.Logic.Job;

namespace AIEngineer.Game
{
    /// <summary>
    /// Passenger Jobs 5.3 uses a sequence of platform tasks, including two
    /// at intermediate stops (unload, then load). The platform does the work
    /// itself, but only while the coaches are stopped with a loco attached.
    /// </summary>
    internal sealed class PassengerStop
    {
        private const string City = "PassengerJobs.Platforms.CityLoadingTask";
        private const string Rural = "PassengerJobs.Platforms.RuralLoadingTask";

        public readonly WarehouseTask Task;
        public readonly JobLeg Leg = new JobLeg();
        public double Lower, Upper;
        public string Activity => Task.warehouseTaskType == WarehouseTaskType.Loading ? "Boarding" : "Unloading";

        private PassengerStop(WarehouseTask task) => Task = task;

        internal static bool Recognizes(Task task) => task is WarehouseTask &&
            (task.GetType().FullName == City || task.GetType().FullName == Rural);

        // A rural platform can occupy only a short section of a main-line track.
        // These are indices in the rail's point set, not distances in meters.
        internal static bool TryBounds(WarehouseMachine machine, out int lower, out int upper)
        {
            lower = upper = -1;
            var type = machine.GetType();
            if (!(type.GetProperty("IsYardTrack")?.GetValue(machine) is bool yard))
                return false;
            if (yard)
                return true;
            if (!(type.GetField("LowerBound")?.GetValue(machine) is int from)
                || !(type.GetField("UpperBound")?.GetValue(machine) is int to) || from < 0 || to <= from)
                return false;
            lower = from;
            upper = to;
            return true;
        }

        public static void Read(World world, JobView view, WarehouseTask task, TrainCarRegistry registry)
        {
            var stop = new PassengerStop(task);
            view.Platform = stop;
            view.Kind = (int)view.Job.jobType == 101 ? "Passenger express"
                : (int)view.Job.jobType == 102 ? "Passenger local" : "Passenger";
            var machine = task.warehouseMachine;
            var track = machine?.WarehouseTrack;
            var rail = track?.RailTrack();
            var leg = stop.Leg;
            if (rail == null || !world.Network.TryGetTrack(rail, out leg.ToTrack))
            {
                view.Blocked = "its passenger platform isn't on the network";
                return;
            }
            leg.ToName = track.ID?.FullDisplayID ?? machine.ID;
            stop.Upper = world.Graph.Length(leg.ToTrack);
            var lower = -1;
            var upper = -1;
            if (task.GetType().FullName == Rural)
            {
                leg.ToName = machine.ID ?? leg.ToName;
                var points = rail.GetKinkedPointSet().points;
                if (!TryBounds(machine, out lower, out upper) || upper >= points.Length)
                {
                    view.Blocked = $"can't locate the platform at {leg.ToName}";
                    return;
                }
                if (lower >= 0)
                {
                    stop.Lower = points[lower].span;
                    stop.Upper = points[upper].span;
                }
            }
            if (task.cars == null || task.cars.Count == 0 ||
                (task.warehouseTaskType != WarehouseTaskType.Loading && task.warehouseTaskType != WarehouseTaskType.Unloading))
            {
                view.Blocked = "its passenger stop is incomplete";
                return;
            }
            leg.There = true;
            foreach (var car in task.cars)
            {
                if (car == null || registry == null || !registry.logicCarToTrainCar.TryGetValue(car, out var coach) || coach == null)
                {
                    view.Blocked = "a coach isn't on the map";
                    return;
                }
                if (coach.trainset == null || (leg.Cars.Count > 0 && coach.trainset != leg.Cars[0].trainset))
                {
                    view.Blocked = "couple its coaches together first";
                    return;
                }
                if (leg.Cars.Contains(coach))
                {
                    view.Blocked = "its passenger stop lists a coach twice";
                    return;
                }
                leg.Cars.Add(coach);
                if (car.CurrentTrack != track || (lower >= 0 && (!Within(coach.FrontBogie) || !Within(coach.RearBogie))))
                    leg.There = false;
            }
            view.Legs.Add(leg);

            bool Within(Bogie bogie) => bogie != null && bogie.track == rail &&
                bogie.point1.index >= lower && bogie.point1.index <= upper;
        }
    }

    /// <summary>Called only between orders. Task identity distinguishes two stops at the same platform.</summary>
    internal sealed class PassengerService
    {
        internal enum Action { PickUp, Drive, Wait, LostCoaches, Missed, Stalled }

        private WarehouseTask aimedAt;
        private WarehouseTask waitingAt;
        private int attempts;
        private float since;

        public bool Attached => aimedAt != null || waitingAt != null;

        public Action Next(WarehouseTask task, bool coupled, bool there, float now)
        {
            if (!coupled)
                return !Attached && attempts++ < 2 ? Action.PickUp : Action.LostCoaches;
            if (!there)
            {
                if (aimedAt == task || waitingAt == task)
                    return Action.Missed;
                aimedAt = task;
                return Action.Drive;
            }

            // Passenger Jobs starts after a short delay, then transfers one coach
            // at a time. A stalled transfer must never authorize departure.
            if (waitingAt != task)
            {
                waitingAt = task;
                since = now;
            }
            return now - since > 120 + task.cars.Count * 2 ? Action.Stalled : Action.Wait;
        }
    }
}
