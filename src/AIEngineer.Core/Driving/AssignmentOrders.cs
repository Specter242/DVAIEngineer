using System.Collections.Generic;

namespace AIEngineer.Core.Driving
{
    public enum AssignmentKind { None, Jobs, Sort }
    public enum AssignmentAdmission { Start, Replace, AppendJobs, Conflict, PositionsUnknown }
    public enum AssignmentTurn { Wait, Monitor, Advance, Interrupted }

    /// <summary>Queue boundaries shared by job and yard crews. Orders are identified by
    /// reference: two stops on the same rail can belong to different people.</summary>
    public sealed class AssignmentOrders
    {
        private readonly HashSet<Waypoint> before = new HashSet<Waypoint>();
        private readonly HashSet<Waypoint> mine = new HashSet<Waypoint>();
        private readonly List<Waypoint> issued = new List<Waypoint>();
        public DeferredOrders Later { get; } = new DeferredOrders();

        public static AssignmentAdmission Check(AssignmentKind active, AssignmentKind requested, bool queue, bool scanIncomplete)
        {
            if (scanIncomplete)
                return AssignmentAdmission.PositionsUnknown;
            if (requested == AssignmentKind.None)
                return AssignmentAdmission.Conflict;
            if (active == AssignmentKind.None)
                return AssignmentAdmission.Start;
            if (!queue)
                return AssignmentAdmission.Replace;
            return active == AssignmentKind.Jobs && requested == AssignmentKind.Jobs
                ? AssignmentAdmission.AppendJobs : AssignmentAdmission.Conflict;
        }

        /// <summary>Commit only after validation. A hold survives replacement.</summary>
        public void Attach(Engineer engineer, bool queue)
        {
            if (queue)
            {
                for (var i = 0; i < engineer.Queue.Count; i++)
                    before.Add(engineer.Queue[i]);
            }
            else
                engineer.ClearQueue();
            engineer.SetWaypoints();
        }

        public bool Precedes(Waypoint order) => before.Contains(order);
        public bool Owns(Waypoint order) => mine.Contains(order);

        public AssignmentTurn Turn(Engineer engineer)
        {
            if (engineer.Mode != EngineerMode.Waypoints)
                return AssignmentTurn.Interrupted;
            if (engineer.Paused)
                return AssignmentTurn.Wait;
            if (engineer.Queue.Count == 0 || Later.AtHead(engineer))
                return AssignmentTurn.Advance;
            var head = engineer.Queue[0];
            if (before.Contains(head))
                return AssignmentTurn.Wait;
            return Owns(head) ? AssignmentTurn.Monitor : AssignmentTurn.Interrupted;
        }

        public void Queue(Engineer engineer, Waypoint order)
        {
            mine.Add(order);
            issued.Add(order);
            Later.InsertBefore(engineer, order);
        }

        // A temporary move clear of a switch needs no pickup or set-out outcome.
        public void PutFirst(Engineer engineer, Waypoint move)
        {
            mine.Add(move);
            engineer.PutFirst(move);
        }

        public bool TakeOutcome(Engineer engineer, out Waypoint order)
        {
            order = issued.Count == 0 ? null : issued[0];
            if (order == null)
                return false;
            for (var i = 0; i < engineer.Queue.Count; i++)
                if (ReferenceEquals(engineer.Queue[i], order))
                    return false;
            issued.RemoveAt(0);
            return true;
        }

        public void ForgetOutcome(Waypoint order) => issued.Remove(order);

        public void RemoveMine(Engineer engineer)
        {
            for (var i = engineer.Queue.Count - 1; i >= 0; i--)
                if (Owns(engineer.Queue[i]))
                    engineer.RemoveAt(i);
            issued.Clear();
            mine.Clear();
        }
    }
}
