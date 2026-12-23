using System;
using System.Collections.Generic;
using System.Text;
using AIEngineer.Core.Driving;

namespace AIEngineer.Game
{
    /// <summary>Report a persistent circular wait once, without moving any train.</summary>
    internal sealed class TrafficWatch
    {
        private readonly DeadlockWatch watch = new DeadlockWatch();
        private readonly Dictionary<int, int> waits = new Dictionary<int, int>();
        private readonly Dictionary<int, Session> crews = new Dictionary<int, Session>();
        private readonly Action<IReadOnlyList<int>> warn;
        private float observedAt;

        internal TrafficWatch() => warn = Warn;

        internal void Reset()
        {
            watch.Reset();
            crews.Clear();
            waits.Clear();
        }

        internal void Observe(List<Session> active, float now, World world)
        {
            if (world.Occupancy.ScanIncomplete)
            {
                Reset();
                return;
            }
            waits.Clear();
            crews.Clear();
            foreach (var crew in active)
            {
                var engineer = crew.Engineer;
                if (engineer.Mode != EngineerMode.Waypoints || engineer.Paused || engineer.Queue.Count == 0
                    || !engineer.BlockingTrain.HasValue || !crew.HasState || crew.NextTick < now - 2
                    || crew.Loco == null || crew.Loco.trainset == null || crew.Loco.trainset.id != crew.State.Owner
                    || Math.Abs(crew.State.SpeedTowardA) >= Engineer.StandingSpeed)
                    continue;
                var blocker = engineer.ConfirmedBlocker(crew.State, world);
                if (!blocker.HasValue)
                    continue;
                waits[crew.State.Owner] = blocker.Value;
                crews[crew.State.Owner] = crew;
            }
            observedAt = now;
            watch.Observe(waits, now, warn);
            crews.Clear();
        }

        private void Warn(IReadOnlyList<int> cycle)
        {
            var text = new StringBuilder("Circular wait: ");
            for (var i = 0; i <= cycle.Count; i++)
            {
                if (i > 0)
                    text.Append(" → ");
                text.Append(crews[cycle[i % cycle.Count]].Name);
            }
            text.Append(". Check the map and route one train to a clear siding.");
            var message = text.ToString();
            foreach (var owner in cycle)
            {
                crews[owner].RecordEvent(message);
                crews[owner].Fleet.ReportIncident(observedAt, message);
            }
            Main.Notify(message);
        }
    }
}
