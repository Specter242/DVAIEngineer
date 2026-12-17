using System;
using System.Collections.Generic;

namespace AIEngineer.Core.Tracks
{
    /// <summary>
    /// Speeds a custom map posts on its own tracks (Mapify's track speed
    /// profiles), which know what curvature can't: yards, sidings, industry
    /// spurs, and the line's timetable speed.
    /// </summary>
    public static class PostedSpeed
    {
        public const double KmhPerMph = 1.609344;

        /// <summary>The longest track at a switch taken for one of its legs, m.</summary>
        private const double LongestLeg = 80;

        /// <summary>Switches met one right after another that are followed to reach plain track.</summary>
        private const int MostSwitchesFollowed = 8;

        /// <summary>
        /// A track's posted limits from the map's intervals (fractions of its
        /// length, mph each way), or null when they don't cover the track
        /// properly. Where the two directions differ, the lower one holds.
        /// </summary>
        public static SpeedLimitProfile FromIntervals(double length, float[] from, float[] to, int[] forwardMph, int[] reverseMph)
        {
            if (!(length > 0) || from == null || to == null || forwardMph == null || reverseMph == null || from.Length == 0
                || from.Length != to.Length || from.Length != forwardMph.Length || from.Length != reverseMph.Length)
                return null;
            var offsets = new List<double>();
            var speeds = new List<double>();
            var end = 0.0;
            for (var i = 0; i < from.Length; i++)
            {
                var mph = Math.Min(forwardMph[i], reverseMph[i]);
                // Negated, so a NaN fails too.
                if (!(Math.Abs(from[i] - end) < 1e-4) || !(to[i] > from[i]) || mph <= 0)
                    return null;
                end = to[i];
                var speed = mph * KmhPerMph / 3.6;
                if (speeds.Count > 0 && speeds[speeds.Count - 1] == speed)
                    continue;
                offsets.Add(i == 0 ? 0 : from[i] * length);
                speeds.Add(speed);
            }
            return Math.Abs(end - 1) < 1e-4 ? new SpeedLimitProfile(offsets.ToArray(), speeds.ToArray()) : null;
        }

        /// <summary>
        /// The graph with each track held to the lower of its own limits (the
        /// curves', the yard cap) and the map's posted ones. Tracks with none
        /// posted (null) keep their own; with none at all the graph is returned as it is.
        /// </summary>
        /// <param name="graph">The network, with its own limits.</param>
        /// <param name="posted">Each track's posted limits, or null.</param>
        /// <param name="turns">How far each track turns from end to end, radians: tells a switch's straight leg.</param>
        public static TrackGraph Apply(TrackGraph graph, IReadOnlyList<SpeedLimitProfile> posted, IReadOnlyList<double> turns)
        {
            var any = false;
            for (var t = 0; t < graph.TrackCount && !any; t++)
                any = posted[t] != null;
            if (!any)
                return graph;
            var effective = new SpeedLimitProfile[graph.TrackCount];
            for (var t = 0; t < effective.Length; t++)
                effective[t] = posted[t];
            RaiseRunningLegs(graph, posted, turns, effective);
            for (var t = 0; t < effective.Length; t++)
                effective[t] = effective[t] == null ? graph.Limits(t) : SpeedLimitProfile.Lower(graph.Limits(t), effective[t]);
            return graph.WithLimits(effective);
        }

        /// <summary>
        /// A map posts one turnout speed on every leg of a switch, the line's
        /// own included: taken literally, a train on the main would slow to
        /// 10 mph at every siding. The leg the line runs on over (the one
        /// between the fastest tracks, or the straighter of two alike) takes
        /// the speed of the track either side. The others keep the turnout's.
        /// </summary>
        private static void RaiseRunningLegs(TrackGraph graph, IReadOnlyList<SpeedLimitProfile> posted, IReadOnlyList<double> turns, SpeedLimitProfile[] effective)
        {
            var isLeg = new bool[graph.TrackCount];
            for (var j = 0; j < graph.JunctionCount; j++)
            {
                foreach (var (track, _) in graph.Junction(j).Branches)
                    isLeg[track] = posted[track] != null && graph.Length(track) <= LongestLeg;
            }
            for (var j = 0; j < graph.JunctionCount; j++)
            {
                var junction = graph.Junction(j);
                var best = -1;
                var bestSpeed = 0.0;
                foreach (var (track, end) in junction.Branches)
                {
                    if (!isLeg[track])
                        continue;
                    var speed = Math.Min(Reached(graph, posted, isLeg, junction.StemTrack, junction.StemEnd, MostSwitchesFollowed),
                        Beyond(graph, posted, isLeg, track, Opposite(end), MostSwitchesFollowed));
                    if (best < 0 || speed > bestSpeed || (speed == bestSpeed && Math.Abs(turns[track]) < Math.Abs(turns[best])))
                    {
                        best = track;
                        bestSpeed = speed;
                    }
                }
                if (best >= 0 && bestSpeed > posted[best].MinLimit(0, graph.Length(best)))
                    effective[best] = new SpeedLimitProfile(new[] { 0.0 }, new[] { bestSpeed });
            }
        }

        /// <summary>The fastest plain track's posted speed past this end of a track (0 at a dead end or where none is posted).</summary>
        private static double Beyond(TrackGraph graph, IReadOnlyList<SpeedLimitProfile> posted, bool[] isLeg, int track, TrackEnd end, int depth)
        {
            var best = 0.0;
            if (depth > 0)
            {
                foreach (var link in graph.Links(track, end))
                    best = Math.Max(best, Reached(graph, posted, isLeg, link.Track, link.End, depth - 1));
            }
            return best;
        }

        private static double Reached(TrackGraph graph, IReadOnlyList<SpeedLimitProfile> posted, bool[] isLeg, int track, TrackEnd end, int depth)
        {
            if (isLeg[track])
                return Beyond(graph, posted, isLeg, track, Opposite(end), depth);
            return posted[track]?.LimitAt(graph.OffsetOf(track, end)) ?? 0;
        }

        private static TrackEnd Opposite(TrackEnd end) => end == TrackEnd.Start ? TrackEnd.End : TrackEnd.Start;
    }
}
