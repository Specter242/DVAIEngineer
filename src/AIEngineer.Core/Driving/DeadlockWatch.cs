using System;
using System.Collections.Generic;

namespace AIEngineer.Core.Driving
{
    /// <summary>
    /// Observes stopped trains only. A chain ending at standing cars or an
    /// occupied exit is not a cycle. This watch never changes a crew's orders.
    /// </summary>
    public sealed class DeadlockWatch
    {
        // Allow a normal two-train meet to yield and replan (default 20 s x 3).
        // A larger cycle has no such protocol. Warn before the first replan.
        public const double PairSeconds = 75;
        public const double CycleSeconds = 15;
        private const double MaxSampleGap = 2;

        private struct Edge
        {
            internal int Blocker;
            internal double Since;
            internal bool Warned;
        }

        private Dictionary<int, Edge> previous = new Dictionary<int, Edge>();
        private Dictionary<int, Edge> current = new Dictionary<int, Edge>();
        private readonly Dictionary<int, int> visited = new Dictionary<int, int>();
        private readonly List<int> path = new List<int>();
        private double last;

        public void Reset()
        {
            previous.Clear();
            current.Clear();
        }

        /// <summary>One complete snapshot, in game seconds. The callback's list
        /// is scratch storage valid only during the call, in blocking order.</summary>
        public void Observe(Dictionary<int, int> waits, double now, Action<IReadOnlyList<int>> warn)
        {
            if (now < last || now - last > MaxSampleGap)
                Reset();
            last = now;
            current.Clear();
            visited.Clear();
            foreach (var pair in waits)
            {
                if (pair.Key < 0 || pair.Value < 0 || pair.Key == pair.Value)
                    continue;
                if (!previous.TryGetValue(pair.Key, out var edge) || edge.Blocker != pair.Value)
                    edge = new Edge { Blocker = pair.Value, Since = now };
                current.Add(pair.Key, edge);
            }

            // Each train waits on at most one other. Walk each edge once,
            // marking completed paths with -1 to skip shared suffixes.
            foreach (var start in waits.Keys)
            {
                if (visited.ContainsKey(start))
                    continue;
                path.Clear();
                var id = start;
                while (current.TryGetValue(id, out var edge))
                {
                    if (visited.TryGetValue(id, out var index))
                    {
                        if (index >= 0)
                        {
                            for (var i = 0; i < index; i++)
                                visited[path[i]] = -1;
                            path.RemoveRange(0, index);
                            CheckCycle(now, warn);
                        }
                        break;
                    }
                    visited.Add(id, path.Count);
                    path.Add(id);
                    id = edge.Blocker;
                }
                foreach (var owner in path)
                    visited[owner] = -1;
            }
            (previous, current) = (current, previous);
        }

        private void CheckCycle(double now, Action<IReadOnlyList<int>> warn)
        {
            var threshold = path.Count == 2 ? PairSeconds : CycleSeconds;
            var fresh = false;
            foreach (var owner in path)
            {
                var edge = current[owner];
                if (now - edge.Since < threshold)
                    return;
                fresh |= !edge.Warned;
            }
            if (!fresh)
                return;
            foreach (var owner in path)
            {
                var edge = current[owner];
                edge.Warned = true;
                current[owner] = edge;
            }
            warn(path);
        }
    }
}
