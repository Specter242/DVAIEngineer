using AIEngineer.Core.Driving;
using UnityEngine;

namespace AIEngineer.Game
{
    internal sealed partial class Session
    {
        // Never retain cars, orders or jobs in the event log. No storage for unused sessions.
        private EngineerHistory history;

        public int HistoryCount => history?.Count ?? 0;
        public string HistoryLine(int newestFirstIndex) => history?.Line(newestFirstIndex) ?? string.Empty;

        internal void RecordEvent(string text)
        {
            if (history == null)
                history = new EngineerHistory();
            history.Record(Time.time, text);
        }

        private void ObserveHistory(float now, Waypoint previousHead)
        {
            if (previousHead != null && previousHead.Outcome != OrderOutcome.None &&
                (Engineer.Queue.Count == 0 || !ReferenceEquals(previousHead, Engineer.Queue[0])))
                RecordEvent($"{previousHead.Label ?? previousHead.Action.ToString()} — {previousHead.Outcome}");
            if (history == null && Engineer.Reason != EngineerReason.None)
                history = new EngineerHistory();
            history?.Observe(now, Engineer.Reason, Engineer.Status);
        }

        /// <summary>Only the caller decides whether to put this text on the clipboard.</summary>
        public string HistoryReport()
        {
            var state = HasState ? $" · {State.CarCount} cars · {State.SpeedTowardA * 3.6:F1} km/h toward A" : "";
            var header = $"AI Engineer {Main.Mod?.Info?.Version} · {Name} · {Engineer.Mode} · {Engineer.Queue.Count} orders{state} · {Engineer.Reason} · {Engineer.Status}";
            return (history ?? new EngineerHistory()).Report(header);
        }
    }
}
