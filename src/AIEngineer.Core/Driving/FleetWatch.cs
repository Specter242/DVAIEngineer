using System;

namespace AIEngineer.Core.Driving
{
    public enum FleetState { Available, Running, Waiting, Attention }

    /// <summary>Sampled on the crew's own ticks. No tablet or per-frame polling required.</summary>
    public sealed class FleetWatch
    {
        private EngineerReason reason;
        private bool paused, warehouse;
        private double since, incidentAt;
        private string incident;

        public FleetState State { get; private set; }
        public bool NeedsAttention => State == FleetState.Attention || incident != null;
        public bool NeedsOperator => warehouse && !paused;
        public bool HasIncident => incident != null;
        public string Incident => incident;
        public double Elapsed(double now) => Math.Max(0, now - (incident != null ? incidentAt : since));

        public void Reset()
        {
            reason = EngineerReason.None;
            State = FleetState.Available;
            paused = warehouse = false;
            since = 0;
            incident = null;
        }

        public void ReportIncident(double now, string message)
        {
            incident = message;
            incidentAt = now;
        }

        public void Acknowledge() => incident = null;

        public void Observe(double now, EngineerReason current, string status, bool onHold,
            bool atWarehouse, bool standing, bool empty)
        {
            // A failed coupling lasts just one tick. Keep it visible even after
            // the engineer continues to another job or stops awaiting orders.
            if (current == EngineerReason.CouplingFailed && current != reason)
            {
                ReportIncident(now, string.IsNullOrEmpty(status) ? "Coupling failed" : status);
            }
            if (current != reason || onHold != paused || atWarehouse != warehouse)
                since = now;
            reason = current;
            paused = onHold;
            warehouse = atWarehouse;
            var seconds = now - since;
            if (current == EngineerReason.OffTrack || current == EngineerReason.CannotHold
                || current == EngineerReason.BadTrack || current == EngineerReason.GoalUnderTrain
                || (current == EngineerReason.WaitImpossible && !onHold)
                || (current == EngineerReason.Traction && empty) || (atWarehouse && !onHold))
                State = FleetState.Attention;
            else if (onHold)
                State = FleetState.Waiting;
            else if (current == EngineerReason.None)
                State = empty && standing ? FleetState.Available : FleetState.Running;
            else if (current == EngineerReason.ScheduledWait)
                State = FleetState.Waiting;
            else if (seconds >= 300)
                // Use the same five-minute threshold as the standing-order warning.
                State = FleetState.Attention;
            else
                State = FleetState.Waiting;
        }
    }
}
