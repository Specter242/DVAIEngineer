using AIEngineer.Core.Driving;

namespace AIEngineer.Game
{
    internal interface IAssignment
    {
        AssignmentOrders Orders { get; }
        void ResetRouteWait();
        void Cancel(Session session, string why);
        void ReleaseCars();
    }

    internal sealed partial class Session
    {
        // At most one crew may own moves in the queue. The tablet's undo and
        // status readers still see the concrete run, including during retries.
        private IAssignment assignment;
        public JobRun Jobs => assignment as JobRun;
        public SortRun Sort => assignment as SortRun;

        internal AssignmentOrders ActiveOrders => assignment?.Orders;
        internal TrainCar[] CarsAtHold => pausedCars;

        // Only after explicit approval and validation. While rebuilding an assignment
        // its own Start methods must not cut cars or begin a move.
        internal void StageRestoredWork()
        {
            if (Engineer.Mode != EngineerMode.Off || assignment != null)
                throw new System.InvalidOperationException("The locomotive already has work");
            pausedCars = Loco.trainset.cars.ToArray();
            Engineer.SetWaypoints();
            Engineer.Pause();
        }

        internal void AbandonRestoredWork()
        {
            CancelAssignment("saved work could not be resumed");
            Engineer.SetOff();
            pausedCars = null;
        }

        internal AssignmentAdmission Admission(AssignmentKind requested, bool queue)
        {
            var active = Jobs != null ? AssignmentKind.Jobs : Sort != null ? AssignmentKind.Sort : AssignmentKind.None;
            return AssignmentOrders.Check(active, requested, queue, world.Occupancy.ScanIncomplete);
        }

        /// <summary>Commit a validated handoff. Returns a waiting message or null to start immediately.</summary>
        internal string Assign(IAssignment run, bool queue)
        {
            if (assignment != null)
            {
                if (queue)
                    throw new System.InvalidOperationException("Cannot overwrite a queued assignment");
                CancelAssignment(run is JobRun
                    ? Jobs != null ? "it was handed other jobs" : "it was handed jobs"
                    : Jobs != null ? "it was ordered to sort a yard" : "it was given another yard to sort");
            }
            LeaveHelper();
            Engineer.SetRepeatStops(false);
            run.Orders.Attach(Engineer, queue);
            assignment = run;
            AssignmentSaves.Accepted(this);
            Host.Wake(this);
            return Paused ? "Held by request"
                : run.Orders.Turn(Engineer) == AssignmentTurn.Wait ? "Waiting its turn behind the orders queued"
                : null;
        }

        internal bool CanTick(IAssignment run)
        {
            if (!ReferenceEquals(assignment, run))
                return false;
            if (Engineer.Mode == EngineerMode.Waypoints)
                return !Paused;
            CancelAssignment("the engineer was given another mode");
            return false;
        }

        internal void CancelAssignment(string why)
        {
            var run = assignment;
            if (run == null)
                return;
            CompleteAssignment(run);
            run.Cancel(this, why);
        }

        // A failed move must also leave no orphan pickup ahead of the next
        // run. Only remove this run's orders, never a player's deferred ones.
        internal void CompleteAssignment(IAssignment run)
        {
            if (!ReferenceEquals(assignment, run))
                return;
            assignment = null;
            run.Orders.RemoveMine(Engineer);
            run.ReleaseCars();
        }
    }
}
