using System;
#if COMMS_TABLET
using CommsTablet.Core.Tracks;

namespace CommsTablet.Core.Routing
#else
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Routing
#endif
{
    /// <summary>Extra uphill running time in equivalent meters at the order's speed cap.</summary>
    public readonly struct ClimbCost
    {
        // A kilometer at risk of stalling is worth up to 25 extra kilometers of detour.
        private const double StallPenaltyPerMeter = 25;
        private readonly double weight, grip, power, speed;

        public ClimbCost(double massKg, double gripNewtons, double wheelWatts, double speedMs)
        {
            weight = massKg * 9.81;
            grip = gripNewtons;
            power = wheelWatts;
            speed = speedMs;
        }

        public double Extra(TrackGraph graph, int track, double from, double to)
        {
            var grades = graph.Grades(track);
            if (grades == null || !(weight > 0 && speed > 0 && (power > 0 || grip > 0)) || from == to)
                return 0;

            var width = graph.Length(track) / grades.Length;
            var direction = Math.Sign(to - from);
            var start = Math.Min(from, to);
            var end = Math.Max(from, to);
            var limits = graph.Limits(track);
            var extra = 0.0;
            var limit = 0;
            for (var i = Math.Max(0, (int)(start / width)); i < grades.Length && i * width < end; i++)
            {
                var rise = direction * grades[i];
                if (!(rise > 0))
                    continue;
                var a = Math.Max(start, i * width);
                var b = Math.Min(end, (i + 1) * width);
                // Same rolling allowance as a steam start. A grip deficit suggests a
                // stall, but momentum or sand may still get us over a short crest.
                var force = weight * (rise + 0.002);
                if (grip > 0 && force > grip)
                {
                    extra += (b - a) * StallPenaltyPerMeter;
                    continue;
                }
                if (!(power > 0))
                    continue;
                var attainable = power / force;
                if (attainable >= speed)
                    continue;
                // Only charge time lost to the climb. A curve may already be slower.
                while (a < b)
                {
                    while (limit + 1 < limits.Count && limits.OffsetAt(limit + 1) <= a)
                        limit++;
                    var next = limit + 1 < limits.Count ? Math.Min(b, limits.OffsetAt(limit + 1)) : b;
                    var cap = Math.Min(speed, limits.SpeedAt(limit));
                    if (attainable < cap)
                        extra += (next - a) * Math.Min(StallPenaltyPerMeter, speed * (1 / attainable - 1 / cap));
                    a = next;
                }
            }
            return extra;
        }
    }
}
