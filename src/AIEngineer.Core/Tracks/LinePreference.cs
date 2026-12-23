using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

#if COMMS_TABLET
namespace CommsTablet.Core.Tracks
#else
namespace AIEngineer.Core.Tracks
#endif
{
    /// <summary>What a track's name says it is on the line.</summary>
    public enum LineRole : byte
    {
        /// <summary>Nothing.</summary>
        None = 0,

        /// <summary>The main line, on a map that names it ("main-12").</summary>
        MainLine,

        /// <summary>A passing loop's main track, named so by Double Track.</summary>
        LoopMain,

        /// <summary>A passing loop's siding, named so by Double Track.</summary>
        LoopSiding,
    }

    /// <summary>
    /// Which track a train should take where two run side by side: the main
    /// line, not its passing siding; and on double track, the right-hand one.
    /// Worked out once from the tracks' names and lines as the graph is built.
    /// </summary>
    public sealed class LinePreference
    {
        /// <summary>The longest passing siding looked for, in meters.</summary>
        private const double LongestSiding = 4000;

        /// <summary>The shortest track that counts as a double-track section's, in meters.</summary>
        private const double ShortestDouble = 250;

        /// <summary>The shortest track that counts as the one beside it, in meters: a section's other line may be in several pieces.</summary>
        private const double ShortestBeside = 100;

        /// <summary>Double track's spacing, center to center, in meters (Double Track lays it at 4.5).</summary>
        private const double MinGap = 3.5, MaxGap = 5.5;

        /// <summary>How much of a track must run beside the other, all on one side.</summary>
        private const double Beside = 0.75;

        private static readonly Regex Loop = new Regex(@"^\[y#?\]_\[doubletrack\]_\[(main|siding)-", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // A map's own convention: "main-12", "[#] main-a13-2" where no signs are generated.
        private static readonly Regex Main = new Regex(@"^(\[#\] )?main-\w", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly double[] sidingShares;
        private readonly sbyte[] rightHand;

        private LinePreference(double[] sidingShares, sbyte[] rightHand)
        {
            this.sidingShares = sidingShares;
            this.rightHand = rightHand;
        }

        /// <summary>The part of a passing siding this track makes up, 0 to 1; 0 for a track that isn't one's.</summary>
        public double SidingShare(int track) => sidingShares[track];

        /// <summary>Whether running this way along a track is on the left of double track.</summary>
        public bool WrongHand(int track, TrackDirection direction) => rightHand[track] != 0 && rightHand[track] != (sbyte)direction;

        /// <summary>Whether a track is one of a double-track section's two.</summary>
        public bool IsDouble(int track) => rightHand[track] != 0;

        public static LineRole RoleOf(string name)
        {
            if (string.IsNullOrEmpty(name))
                return LineRole.None;
            var m = Loop.Match(name);
            if (m.Success)
                return char.ToLowerInvariant(m.Groups[1].Value[0]) == 'm' ? LineRole.LoopMain : LineRole.LoopSiding;
            return Main.IsMatch(name) ? LineRole.MainLine : LineRole.None;
        }

        internal static LinePreference Find(TrackGraph graph, IReadOnlyList<LineRole> roles, IReadOnlyList<MapPoint[]> lines)
        {
            var shares = new double[graph.TrackCount];
            var named = false;
            for (var t = 0; t < shares.Length; t++)
            {
                if (roles[t] == LineRole.LoopSiding)
                    shares[t] = 1;
                named |= roles[t] == LineRole.MainLine;
            }
            if (named)
                FindSidings(graph, MainRoute(graph, roles), shares);
            return new LinePreference(shares, FindDouble(graph, roles, lines, named));
        }

        /// <summary>The tracks named main line, and the short pieces (a switch's legs) that join them to each other.</summary>
        private static bool[] MainRoute(TrackGraph graph, IReadOnlyList<LineRole> roles)
        {
            const double longestPiece = 60;
            var main = new bool[graph.TrackCount];
            for (var t = 0; t < main.Length; t++)
                main[t] = roles[t] == LineRole.MainLine;

            bool Leads(int track, TrackEnd end, int depth)
            {
                foreach (var link in graph.Links(track, end))
                {
                    if (roles[link.Track] == LineRole.MainLine)
                        return true;
                    if (depth > 0 && graph.Length(link.Track) < longestPiece && graph.YardOf(link.Track) < 0 && Leads(link.Track, link.End.Other(), depth - 1))
                        return true;
                }
                return false;
            }

            for (var t = 0; t < main.Length; t++)
            {
                if (!main[t] && graph.Length(t) < longestPiece && graph.YardOf(t) < 0)
                    main[t] = Leads(t, TrackEnd.Start, 3) && Leads(t, TrackEnd.End, 3);
            }
            return main;
        }

        /// <summary>
        /// Passing sidings: the shortest way off the main line at a switch
        /// and back onto it farther on, where the main line gets there too.
        /// A yard's car tracks have their own price, and aren't followed.
        /// </summary>
        private static void FindSidings(TrackGraph graph, bool[] main, double[] shares)
        {
            for (var j = 0; j < graph.JunctionCount; j++)
            {
                var info = graph.Junction(j);
                if (!main[info.StemTrack])
                    continue;
                foreach (var (leg, legEnd) in info.Branches)
                {
                    if (main[leg] || graph.IsSiding(leg))
                        continue;
                    foreach (var (through, throughEnd) in info.Branches)
                    {
                        if (!main[through])
                            continue;
                        var along = Walk(graph, through, throughEnd, t => main[t], t => false, out _);
                        var off = Walk(graph, leg, legEnd, t => !main[t] && !graph.IsSiding(t), t => main[t], out var back);
                        if (back < 0 || !along.ContainsKey(back))
                            continue;
                        var path = new List<int>();
                        var total = 0.0;
                        for (var n = off[back].From; n >= 0; n = off[n].From)
                        {
                            path.Add(n / 2);
                            total += graph.Length(n / 2);
                        }
                        foreach (var t in path)
                            shares[t] = Math.Max(shares[t], graph.Length(t) / total);
                    }
                }
            }
        }

        /// <summary>
        /// The shortest ways on from a track entered by an end, running
        /// forward only: by track and the end entered, the one before and
        /// the meters to its far end. Stops at the first track
        /// <paramref name="goal"/> accepts (-1 if none is reached).
        /// </summary>
        private static Dictionary<int, (double Meters, int From)> Walk(TrackGraph graph, int track, TrackEnd entered, Func<int, bool> allowed,
            Func<int, bool> goal, out int reached)
        {
            var best = new Dictionary<int, (double Meters, int From)> { [track * 2 + (int)entered] = (graph.Length(track), -1) };
            var open = new SortedSet<(double Meters, int Node)> { (graph.Length(track), track * 2 + (int)entered) };
            reached = -1;
            while (open.Count > 0)
            {
                var (meters, node) = open.Min;
                open.Remove(open.Min);
                if (goal(node / 2))
                {
                    reached = node;
                    break;
                }
                if (meters > LongestSiding)
                    continue;
                foreach (var link in graph.Links(node / 2, ((TrackEnd)(node & 1)).Other()))
                {
                    var isGoal = goal(link.Track);
                    if (!isGoal && !allowed(link.Track))
                        continue;
                    var next = link.Track * 2 + (int)link.End;
                    // The main line rejoined counts from where it's rejoined, not its far end.
                    var cost = meters + (isGoal ? 0 : graph.Length(link.Track));
                    if (best.TryGetValue(next, out var known))
                    {
                        if (known.Meters <= cost)
                            continue;
                        open.Remove((known.Meters, next));
                    }
                    best[next] = (cost, node);
                    open.Add((cost, next));
                }
            }
            return best;
        }

        /// <summary>
        /// Double track: two through tracks side by side for most of their
        /// length. Gives each the way along it that keeps the other on the
        /// left. A passing loop's tracks are worked both ways, and a yard's
        /// aren't the line; where a map names its main line, only that counts.
        /// </summary>
        private static sbyte[] FindDouble(TrackGraph graph, IReadOnlyList<LineRole> roles, IReadOnlyList<MapPoint[]> lines, bool named)
        {
            const double cell = 20;
            var right = new sbyte[graph.TrackCount];
            var cells = new Dictionary<(int, int), List<(int Track, MapPoint Point)>>();
            var candidates = new List<int>();
            for (var t = 0; t < right.Length; t++)
            {
                if (roles[t] != (named ? LineRole.MainLine : LineRole.None) || graph.YardOf(t) >= 0 || graph.Length(t) < ShortestBeside
                    || lines[t] == null || lines[t].Length < 3 || graph.Links(t, TrackEnd.Start).Length == 0 || graph.Links(t, TrackEnd.End).Length == 0)
                    continue;
                candidates.Add(t);
                foreach (var p in lines[t])
                {
                    var key = ((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Z / cell));
                    if (!cells.TryGetValue(key, out var list))
                        cells[key] = list = new List<(int, MapPoint)>();
                    list.Add((t, p));
                }
            }
            foreach (var t in candidates)
            {
                if (graph.Length(t) < ShortestDouble)
                    continue;
                var line = lines[t];
                int asked = 0, onRight = 0, onLeft = 0;
                for (var i = 1; i < line.Length - 1; i += 4)
                {
                    asked++;
                    double dx = line[i + 1].X - line[i - 1].X, dz = line[i + 1].Z - line[i - 1].Z;
                    var length = Math.Sqrt(dx * dx + dz * dz);
                    if (!(length > 0))
                        continue;
                    dx /= length;
                    dz /= length;
                    // A point of the other line abreast of this one, within half the spacing of the points.
                    var abreast = length / 4 + 0.5;
                    int cx = (int)Math.Floor(line[i].X / cell), cz = (int)Math.Floor(line[i].Z / cell);
                    var side = 0;
                    for (var x = cx - 1; x <= cx + 1 && side == 0; x++)
                    {
                        for (var z = cz - 1; z <= cz + 1 && side == 0; z++)
                        {
                            if (!cells.TryGetValue((x, z), out var near))
                                continue;
                            foreach (var (other, p) in near)
                            {
                                if (other == t)
                                    continue;
                                double ox = p.X - line[i].X, oz = p.Z - line[i].Z;
                                var across = ox * dz - oz * dx;   // To the right of the track's own way, x east and z north.
                                if (Math.Abs(ox * dx + oz * dz) > abreast || Math.Abs(across) < MinGap || Math.Abs(across) > MaxGap)
                                    continue;
                                side = Math.Sign(across);
                                break;
                            }
                        }
                    }
                    if (side > 0)
                        onRight++;
                    else if (side < 0)
                        onLeft++;
                }
                if (asked > 0 && Math.Max(onRight, onLeft) - Math.Min(onRight, onLeft) >= Beside * asked)
                    right[t] = (sbyte)(onLeft > onRight ? TrackDirection.Forward : TrackDirection.Backward);
            }
            return right;
        }
    }
}
