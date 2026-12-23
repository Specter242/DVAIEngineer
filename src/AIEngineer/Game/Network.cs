using System;
using System.Collections.Generic;
using System.Diagnostics;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using DV.PointSet;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>
    /// The game's track network as the engine-free graph, built once per
    /// world load: tracks and junctions indexed both ways, each track's
    /// curve limits, a simplified polyline per track for the map, and a
    /// grid for finding the track nearest a point.
    /// </summary>
    internal sealed class Network
    {
        private const double GridCell = 100;

        private readonly Dictionary<RailTrack, int> trackIndex = new Dictionary<RailTrack, int>();
        private readonly Dictionary<Junction, int> junctionIndex = new Dictionary<Junction, int>();
        private readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();

        private TrackGraph fixedGraph;
        private readonly List<(TurntableRailTrack Table, int Index)> tables = new List<(TurntableRailTrack, int)>();
        private readonly List<(int Bridge, int Front, TrackEnd Start, int Rear, TrackEnd End)> aligned =
            new List<(int, int, TrackEnd, int, TrackEnd)>();

        private readonly Dictionary<int, (float Angle, float Ready)> observed = new Dictionary<int, (float, float)>();

        // Only consider a spoke where the train stands or the order ends. Do not search
        // every possible bridge on the map when an unrelated order has no path.
        internal bool TryAlign(Waypoint order, TrainState train, OccupancyIndex cars, Func<TrackGraph, int, bool> usable)
        {
            foreach (var (table, bridge) in tables)
            {
                if (table == null || table.currentYRotation != table.targetYRotation ||
                    !observed.TryGetValue(bridge, out var last) || last.Angle != table.currentYRotation ||
                    Time.time < last.Ready || cars.ScanIncomplete || cars.IsOccupied(bridge, int.MinValue))
                    continue;
                foreach (var a in table.trackEnds)
                {
                    if (a?.track == null || !TryGetTrack(a.track, out var first))
                        continue;
                    var relevant = first == train.EndA.Track || first == train.EndB.Track;
                    for (var i = 0; !relevant && i < order.Goals.Count; i++)
                        relevant = first == order.Goals[i].Position.Track;
                    if (!relevant || !ClearPit(table, cars))
                        continue;
                    foreach (var b in table.trackEnds)
                    {
                        if (b?.track == null || !TurntableRailTrack.AnglesEqual(a.angle + 180f, b.angle, 0.5f)
                            || !TryGetTrack(b.track, out var second) || first == second
                            || Graph.TryFindLink(bridge, TrackEnd.Start, first, out _)
                            || Graph.TryFindLink(bridge, TrackEnd.End, first, out _))
                            continue;
                        var trial = fixedGraph.WithAlignedBridge(bridge, first, a.isFirst ? TrackEnd.Start : TrackEnd.End,
                            second, b.isFirst ? TrackEnd.Start : TrackEnd.End);
                        if (!usable(trial, bridge))
                            continue;
                        var controller = TurntableController.FindClosestTo(table.transform.position);
                        if (controller == null || controller.turntable != table || !controller.PlayerControlAllowed)
                            continue;
                        controller.SetAngle(a.angle);
                        observed[bridge] = (table.currentYRotation, Time.time + 30f);
                        return true;
                    }
                }
            }
            return false;
        }

        private bool ClearPit(TurntableRailTrack table, OccupancyIndex cars)
        {
            foreach (var end in table.trackEnds)
                if (end?.track == null || !TryGetTrack(end.track, out var track)
                    || !Turntables.ClearApproach(cars, track, Graph.Length(track), end.isFirst ? TrackEnd.Start : TrackEnd.End))
                    return false;
            return true;
        }

        // Check both live joints. Rebuild only on a change, starting with every bridge isolated.
        public void RefreshTurntables()
        {
            var count = 0;
            var changed = false;
            foreach (var (table, bridge) in tables)
            {
                if (table == null || table.currentYRotation != table.targetYRotation)
                    continue;
                if (!observed.TryGetValue(bridge, out var last) || last.Angle != table.currentYRotation)
                    observed[bridge] = (table.currentYRotation, Mathf.Max(last.Ready, Time.time + 2f));
                var front = table.Track.inBranch;
                var rear = table.Track.outBranch;
                if (front?.track == null || rear?.track == null ||
                    !TryGetTrack(front.track, out var a) || !TryGetTrack(rear.track, out var b))
                    continue;
                var next = (bridge, a, front.first ? TrackEnd.Start : TrackEnd.End, b, rear.first ? TrackEnd.Start : TrackEnd.End);
                if (count == aligned.Count)
                {
                    aligned.Add(next);
                    changed = true;
                }
                else if (!aligned[count].Equals(next))
                {
                    aligned[count] = next;
                    changed = true;
                }
                count++;
            }
            if (!changed && count == aligned.Count)
                return;
            aligned.RemoveRange(count, aligned.Count - count);
            var graph = fixedGraph;
            foreach (var (bridge, a, start, b, end) in aligned)
            {
                graph = graph.WithAlignedBridge(bridge, a, start, b, end);
                var line = Polylines[bridge];
                var points = Tracks[bridge].GetKinkedPointSet().points;
                for (var i = 0; i < line.Length; i++)
                {
                    var point = points[Math.Min(i * 10, points.Length - 1)].position;
                    line[i] = new Vector2((float)point.x, (float)point.z);
                    AddToGrid(line[i], bridge);
                }
            }
            Graph = graph;
            Router = new Router(graph);
        }

        private Network() { }

        public TrackGraph Graph { get; private set; }

        public Router Router { get; private set; }

        public RailTrack[] Tracks { get; private set; }

        /// <summary>Station/yard ID for each track (e.g. "MF", "HB"), or null for main-line tracks.</summary>
        public string[] TrackStations { get; private set; }

        /// <summary>Road level crossings indexed onto tracks as scenes stream in.</summary>
        public CrossingIndex Crossings { get; private set; }

        public Junction[] Junctions { get; private set; }

        /// <summary>Per track: map points (x, z) and their offsets, every few meters.</summary>
        public Vector2[][] Polylines { get; private set; }

        public float[][] PolylineOffsets { get; private set; }

        /// <summary>The network's extent on the map, for fitting the view.</summary>
        public Rect Bounds { get; private set; }

        public bool TryGetTrack(RailTrack track, out int index) => trackIndex.TryGetValue(track, out index);

        public bool TryGetJunction(Junction junction, out int index) => junctionIndex.TryGetValue(junction, out index);

        public static Network Build(double yardCapKmh)
        {
            var watch = Stopwatch.StartNew();
            var network = new Network();
            var tracks = RailTrackRegistryBase.RailTracks;
            var junctions = RailTrackRegistryBase.Junctions;
            var builder = new TrackGraphBuilder();
            var usable = new List<RailTrack>(tracks.Length);
            var polylines = new List<Vector2[]>(tracks.Length);
            var polyOffsets = new List<float[]>(tracks.Length);
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            var offsets = new List<double>();
            var points = new List<MapPoint>();
            var yardNumbers = new Dictionary<string, int>(StringComparer.Ordinal);
            var carTracks = 0;
            var speeds = MapSpeeds.Find();
            var posted = new List<SpeedLimitProfile>(tracks.Length);
            var turns = new List<double>(tracks.Length);

            foreach (var track in tracks)
            {
                if (track == null)
                    continue;
                var set = track.GetKinkedPointSet();
                if (set == null || set.points == null || set.points.Length < 2 || !(set.span > 0.01))
                    continue;
                offsets.Clear();
                points.Clear();
                var line = new List<Vector2>();
                var lineOffsets = new List<float>();
                // Every fourth point (2 m) is plenty for curvature; the map takes every tenth (5 m).
                for (var i = 0; i < set.points.Length; i++)
                {
                    var last = i == set.points.Length - 1;
                    var p = set.points[i];
                    if (i % 4 == 0 || last)
                    {
                        offsets.Add(p.span);
                        points.Add(new MapPoint(p.position.x, p.position.z));
                    }
                    if (i % 10 == 0 || last)
                    {
                        var v = new Vector2((float)p.position.x, (float)p.position.z);
                        line.Add(v);
                        lineOffsets.Add((float)p.span);
                        minX = Math.Min(minX, v.x);
                        maxX = Math.Max(maxX, v.x);
                        minZ = Math.Min(minZ, v.y);
                        maxZ = Math.Max(maxZ, v.y);
                    }
                }
                var inYard = TryReadYard(track, out var yardId, out var siding);
                // An added yard's car tracks may go by their job track IDs alone, without the game's "[Y]" names.
                var cap = IsYardTrack(track) || (inYard && siding) ? yardCapKmh : CurveSpeed.StraightKmh;
                var profile = CurveSpeed.Profile(offsets, points, cap);
                var first = set.points[0].position;
                var lastPoint = set.points[set.points.Length - 1].position;
                var index = builder.AddTrack(set.span, new MapPoint(first.x, first.z), new MapPoint(lastPoint.x, lastPoint.z), profile, Grades(set));
                network.trackIndex[track] = index;
                var role = LinePreference.RoleOf(track.name);
                var course = new MapPoint[line.Count];
                for (var i = 0; i < course.Length; i++)
                    course[i] = new MapPoint(line[i].x, line[i].y);
                builder.SetLine(index, role, course);
                // Double Track's passing loops are named so the game takes every siding for one yard's: they're the line, not a yard.
                if (role == LineRole.None && inYard)
                {
                    if (!yardNumbers.TryGetValue(yardId, out var yardNumber))
                        yardNumbers[yardId] = yardNumber = yardNumbers.Count;
                    builder.SetYard(index, yardNumber, siding);
                    if (siding)
                        carTracks++;
                }
                posted.Add(speeds.Of(track, set.span));
                turns.Add(CurveSpeed.Turn(points));
                usable.Add(track);
                polylines.Add(line.ToArray());
                polyOffsets.Add(lineOffsets.ToArray());
            }

            // The fixed graph excludes moving joints. RefreshTurntables adds live through paths.
            var bridges = new HashSet<RailTrack>();
            foreach (var turntable in UnityEngine.Object.FindObjectsOfType<TurntableRailTrack>())
            {
                if (turntable != null && turntable.Track != null)
                {
                    bridges.Add(turntable.Track);
                    if (network.TryGetTrack(turntable.Track, out var index))
                        network.tables.Add((turntable, index));
                }
            }

            // Plain joints: each track end tied straight to another's.
            foreach (var track in usable)
            {
                if (bridges.Contains(track))
                    continue;
                var index = network.trackIndex[track];
                if (track.inJunction == null && track.inBranch?.track != null && !bridges.Contains(track.inBranch.track)
                    && network.trackIndex.TryGetValue(track.inBranch.track, out var other))
                    builder.Join(index, TrackEnd.Start, other, track.inBranch.first ? TrackEnd.Start : TrackEnd.End);
                if (track.outJunction == null && track.outBranch?.track != null && !bridges.Contains(track.outBranch.track)
                    && network.trackIndex.TryGetValue(track.outBranch.track, out other))
                    builder.Join(index, TrackEnd.End, other, track.outBranch.first ? TrackEnd.Start : TrackEnd.End);
            }

            // Switches: the stem to each branch, in the game's branch order.
            var usableJunctions = new List<Junction>();
            foreach (var junction in junctions)
            {
                if (junction == null || junction.inBranch?.track == null || junction.outBranches == null || junction.outBranches.Count == 0)
                    continue;
                if (!network.trackIndex.TryGetValue(junction.inBranch.track, out var stem))
                    continue;
                var branches = new (int, TrackEnd)[junction.outBranches.Count];
                var ok = true;
                for (var b = 0; b < branches.Length; b++)
                {
                    var branch = junction.outBranches[b];
                    if (branch?.track == null || !network.trackIndex.TryGetValue(branch.track, out var bt))
                    {
                        ok = false;
                        break;
                    }
                    branches[b] = (bt, branch.first ? TrackEnd.Start : TrackEnd.End);
                }
                if (!ok)
                    continue;
                var pos = junction.position - WorldMover.currentMove;
                var j = builder.AddJunction(stem, junction.inBranch.first ? TrackEnd.Start : TrackEnd.End, branches, new MapPoint(pos.x, pos.z));
                network.junctionIndex[junction] = j;
                usableJunctions.Add(junction);
            }

            network.Graph = PostedSpeed.Apply(builder.Build(), posted, turns);
            network.Router = new Router(network.Graph);
            network.Tracks = usable.ToArray();
            network.TrackStations = new string[usable.Count];
            for (var t = 0; t < usable.Count; t++)
                network.TrackStations[t] = StationId(usable[t]);
            PropagateYardSwitchStations(network.Graph, network.TrackStations);
            network.Junctions = usableJunctions.ToArray();
            network.Polylines = polylines.ToArray();
            network.PolylineOffsets = polyOffsets.ToArray();
            network.Bounds = Rect.MinMaxRect(minX, minZ, maxX, maxZ);
            for (var t = 0; t < network.Polylines.Length; t++)
            {
                foreach (var v in network.Polylines[t])
                    network.AddToGrid(v, t);
            }
            network.fixedGraph = network.Graph;
            network.RefreshTurntables();
            network.Crossings = new CrossingIndex(network);
            network.Crossings.ScanLoadedScenes();
            int passing = 0, doubled = 0;
            for (var t = 0; t < network.Graph.TrackCount; t++)
            {
                passing += network.Graph.Preference.SidingShare(t) > 0 ? 1 : 0;
                doubled += network.Graph.Preference.IsDouble(t) ? 1 : 0;
            }
            Main.Log($"Track network: {usable.Count} tracks, {usableJunctions.Count} switches, {bridges.Count} turntables tracked, {network.Crossings.CrossingCount} crossings indexed, {carTracks} car tracks in {yardNumbers.Count} yards, {passing} tracks of passing sidings, {doubled} of double track, {speeds}, built in {watch.ElapsedMilliseconds} ms");
            return network;
        }

        /// <summary>
        /// Writes the graph as JSON (tracks with their ends, lines, links,
        /// and names; switches with their branches and settings), so routing
        /// and the station booklet's pages can be checked offline against the
        /// real network.
        /// </summary>
        public void Export(string path)
        {
            var g = Graph;
            var tracks = new Newtonsoft.Json.Linq.JArray();
            for (var t = 0; t < g.TrackCount; t++)
            {
                var s = g.EndPoint(t, TrackEnd.Start);
                var e = g.EndPoint(t, TrackEnd.End);
                Newtonsoft.Json.Linq.JArray Links(TrackEnd end)
                {
                    var a = new Newtonsoft.Json.Linq.JArray();
                    foreach (var l in g.Links(t, end))
                        a.Add(new Newtonsoft.Json.Linq.JArray(l.Track, (int)l.End, l.Junction, l.Branch));
                    return a;
                }
                // The track's line, as the map draws it: the station booklet's yard pages are laid out from it.
                var pts = new Newtonsoft.Json.Linq.JArray();
                foreach (var v in Polylines[t])
                    pts.Add(new Newtonsoft.Json.Linq.JArray(Math.Round(v.x, 2), Math.Round(v.y, 2)));
                // [offset, km/h] for each limit the engineer keeps to.
                var limits = new Newtonsoft.Json.Linq.JArray();
                for (var k = 0; k < g.Limits(t).Count; k++)
                    limits.Add(new Newtonsoft.Json.Linq.JArray(Math.Round(g.Limits(t).OffsetAt(k), 1), Math.Round(g.Limits(t).SpeedAt(k) * 3.6, 1)));
                tracks.Add(new Newtonsoft.Json.Linq.JObject
                {
                    ["name"] = Tracks[t].name,
                    ["len"] = g.Length(t),
                    ["s"] = new Newtonsoft.Json.Linq.JArray(s.X, s.Z),
                    ["e"] = new Newtonsoft.Json.Linq.JArray(e.X, e.Z),
                    ["pts"] = pts,
                    ["limits"] = limits,
                    ["in"] = Links(TrackEnd.Start),
                    ["out"] = Links(TrackEnd.End),
                });
            }
            var junctions = new Newtonsoft.Json.Linq.JArray();
            for (var j = 0; j < g.JunctionCount; j++)
            {
                var info = g.Junction(j);
                var branches = new Newtonsoft.Json.Linq.JArray();
                foreach (var (track, end) in info.Branches)
                    branches.Add(new Newtonsoft.Json.Linq.JArray(track, (int)end));
                junctions.Add(new Newtonsoft.Json.Linq.JObject
                {
                    ["stem"] = new Newtonsoft.Json.Linq.JArray(info.StemTrack, (int)info.StemEnd),
                    ["branches"] = branches,
                    ["x"] = info.Position.X,
                    ["z"] = info.Position.Z,
                    ["selected"] = Junctions[j].selectedBranch,
                });
            }
            var root = new Newtonsoft.Json.Linq.JObject { ["tracks"] = tracks, ["junctions"] = junctions };
            System.IO.File.WriteAllText(path, root.ToString(Newtonsoft.Json.Formatting.None));
        }

        /// <summary>
        /// The yard a track belongs to, and whether it is one of the yard's
        /// car tracks rather than a lead. By the game's naming first:
        /// "[Y]_[HB]_[C-03-L]" is HB's car track C3L, "[Y]_[HB]_[--]" one of
        /// HB's leads; a track of type M is main line through the station.
        /// Else by its job track ID (added maps and yards), where it has one.
        /// </summary>
        private static bool TryReadYard(RailTrack track, out string yardId, out bool siding)
        {
            yardId = null;
            siding = false;
            if (AIEngineer.Core.Booklet.YardTrackName.TryReadStation(track.name, out yardId, out siding))
                return true;
            try
            {
                var id = track.LogicTrack()?.ID;
                if (id == null || id.IsGeneric() || string.IsNullOrEmpty(id.yardId))
                    return false;
                yardId = id.yardId;
                var parts = id.FullID.Split('-');
                siding = parts[parts.Length - 1] != AIEngineer.Core.Booklet.YardTrackName.MainLineKind;
                return true;
            }
            catch (Exception)
            {
                // Mapify maps and odd tracks may have no logic track.
                return false;
            }
        }

        /// <summary>Yard tracks by the game's naming: "[Y]_[station]_[...]".</summary>
        private static bool IsYardTrack(RailTrack track) => track.name != null && track.name.StartsWith("[Y]", StringComparison.Ordinal);

        /// <summary>
        /// The station/yard code for a yard track, or null for main line. Prefers
        /// <see cref="RailTrack.LogicTrack"/> so Mapify maps work, and falls back
        /// to Derail Valley's "[Y]_[STATION]_[...]" naming for yard throat tracks
        /// whose logic track is generic.
        /// </summary>
        private static string StationId(RailTrack track)
        {
            if (track == null)
                return null;
            try
            {
                var logic = track.LogicTrack();
                if (logic != null && logic.ID != null && !logic.ID.IsGeneric() && !string.IsNullOrEmpty(logic.ID.yardId))
                    return logic.ID.yardId;
            }
            catch (Exception)
            {
                // Mapify maps and odd tracks may have no logic track.
            }
            var name = track.name;
            if (name != null && name.StartsWith("[Y]_[", StringComparison.Ordinal))
            {
                var end = name.IndexOf(']', 5);
                if (end > 5)
                    return name.Substring(5, end - 5);
            }
            return null;
        }

        /// <summary>
        /// Marks short interior yard switch tracks ("[track through]" / "[track diverging]")
        /// whose both ends connect to the same station so shunting across yard switches
        /// stays classified as inside that yard.
        /// </summary>
        private static void PropagateYardSwitchStations(TrackGraph graph, string[] trackStations)
        {
            const double MaxSwitchLength = 45.0;
            bool changed;
            do
            {
                changed = false;
                for (var t = 0; t < trackStations.Length; t++)
                {
                    if (trackStations[t] != null || graph.Length(t) > MaxSwitchLength)
                        continue;
                    var station = CommonStation(graph.Links(t, TrackEnd.Start), graph.Links(t, TrackEnd.End), trackStations);
                    if (station != null)
                    {
                        trackStations[t] = station;
                        changed = true;
                    }
                }
            }
            while (changed);
        }

        private static string CommonStation(IReadOnlyList<TrackLink> startLinks, IReadOnlyList<TrackLink> endLinks, string[] trackStations)
        {
            string match = null;
            for (var i = 0; i < startLinks.Count; i++)
            {
                var s = trackStations[startLinks[i].Track];
                if (s == null)
                    continue;
                for (var j = 0; j < endLinks.Count; j++)
                {
                    if (string.Equals(s, trackStations[endLinks[j].Track], StringComparison.Ordinal))
                    {
                        if (match != null && !string.Equals(match, s, StringComparison.Ordinal))
                            return null;
                        match = s;
                    }
                }
            }
            return match;
        }

        private static long Cell(double x, double z) =>
            ((long)Math.Floor(x / GridCell) << 32) ^ (uint)(int)Math.Floor(z / GridCell);

        private void AddToGrid(Vector2 v, int track)
        {
            var key = Cell(v.x, v.y);
            if (!grid.TryGetValue(key, out var list))
                grid[key] = list = new List<int>(4);
            if (list.Count == 0 || list[list.Count - 1] != track)
            {
                if (!list.Contains(track))
                    list.Add(track);
            }
        }

        /// <summary>
        /// The track position nearest a map point, within <paramref name="maxDistance"/>
        /// meters, by the polyline (then refined on the track's own point set).
        /// </summary>
        private readonly HashSet<int> nearestSeen = new HashSet<int>();

        private static double[] Grades(EquiPointSet set)
        {
            // Keep crests and valleys inside long tracks without pricing every half-meter kink.
            var grades = new double[(int)Math.Ceiling(set.span / 100)];
            var width = set.span / grades.Length;
            var previous = set.points[0].position.y;
            for (var i = 0; i < grades.Length; i++)
            {
                var index = i == grades.Length - 1 ? set.points.Length - 1 : set.GetPointIndexForSpan((i + 1) * width);
                var height = set.points[index].position.y;
                grades[i] = (height - previous) / width;
                previous = height;
            }
            return grades;
        }

        public bool TryFindNearest(Vector2 mapPoint, float maxDistance, out TrackPosition position, out float distance)
        {
            position = default;
            distance = float.MaxValue;
            var best = -1;
            var bestOffset = 0.0;
            var reach = (int)Math.Ceiling(maxDistance / GridCell);
            var cx = (long)Math.Floor(mapPoint.x / GridCell);
            var cz = (long)Math.Floor(mapPoint.y / GridCell);
            // One set for every lookup (the radio asks ten times a second): main thread only.
            var seen = nearestSeen;
            seen.Clear();
            for (var dx = -reach; dx <= reach; dx++)
            {
                for (var dz = -reach; dz <= reach; dz++)
                {
                    var key = ((cx + dx) << 32) ^ (uint)(int)(cz + dz);
                    if (!grid.TryGetValue(key, out var list))
                        continue;
                    foreach (var t in list)
                    {
                        if (!seen.Add(t))
                            continue;
                        var line = Polylines[t];
                        var offs = PolylineOffsets[t];
                        for (var i = 0; i + 1 < line.Length; i++)
                        {
                            var a = line[i];
                            var b = line[i + 1];
                            var ab = b - a;
                            var len2 = ab.sqrMagnitude;
                            var u = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(mapPoint - a, ab) / len2) : 0;
                            var d = (a + ab * u - mapPoint).magnitude;
                            if (d < distance)
                            {
                                distance = d;
                                best = t;
                                bestOffset = offs[i] + (offs[i + 1] - offs[i]) * u;
                            }
                        }
                    }
                }
            }
            if (best < 0 || distance > maxDistance)
                return false;
            position = new TrackPosition(best, Math.Max(0, Math.Min(Graph.Length(best), bestOffset)));
            return true;
        }

        /// <summary>
        /// Appends every track within <paramref name="maxDistance"/> meters of
        /// <paramref name="mapPoint"/> together with the nearest offset on that track
        /// (used to project road crossings across single and double tracks alike).
        /// </summary>
        public void FindTracksNear(Vector2 mapPoint, float maxDistance, List<(int Track, double Offset)> results)
        {
            var reach = (int)Math.Ceiling(maxDistance / GridCell);
            var cx = (long)Math.Floor(mapPoint.x / GridCell);
            var cz = (long)Math.Floor(mapPoint.y / GridCell);
            var seen = nearestSeen;
            seen.Clear();
            var maxSq = maxDistance * maxDistance;
            for (var dx = -reach; dx <= reach; dx++)
            {
                for (var dz = -reach; dz <= reach; dz++)
                {
                    var key = ((cx + dx) << 32) ^ (uint)(int)(cz + dz);
                    if (!grid.TryGetValue(key, out var list))
                        continue;
                    foreach (var t in list)
                    {
                        if (!seen.Add(t))
                            continue;
                        var line = Polylines[t];
                        var offs = PolylineOffsets[t];
                        var bestSq = float.MaxValue;
                        var bestOffset = 0.0;
                        for (var i = 0; i + 1 < line.Length; i++)
                        {
                            var a = line[i];
                            var b = line[i + 1];
                            var ab = b - a;
                            var len2 = ab.sqrMagnitude;
                            var u = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(mapPoint - a, ab) / len2) : 0f;
                            var diff = a + ab * u - mapPoint;
                            var dSq = diff.sqrMagnitude;
                            if (dSq < bestSq)
                            {
                                bestSq = dSq;
                                bestOffset = offs[i] + (offs[i + 1] - offs[i]) * u;
                            }
                        }
                        if (bestSq <= maxSq)
                            results.Add((t, Math.Max(0, Math.Min(Graph.Length(t), bestOffset))));
                    }
                }
            }
        }

        /// <summary>A map point for a track position, from the polyline.</summary>
        public Vector2 MapPointAt(TrackPosition p)
        {
            var line = Polylines[p.Track];
            var offs = PolylineOffsets[p.Track];
            if (line.Length == 1)
                return line[0];
            for (var i = 0; i + 1 < line.Length; i++)
            {
                if (p.Offset <= offs[i + 1] || i + 2 == line.Length)
                {
                    var span = offs[i + 1] - offs[i];
                    var u = span > 1e-6f ? Mathf.Clamp01((float)((p.Offset - offs[i]) / span)) : 0;
                    return Vector2.Lerp(line[i], line[i + 1], u);
                }
            }
            return line[line.Length - 1];
        }

        /// <summary>A world position for a track position, from the track's own point set.</summary>
        public Vector3 WorldPointAt(TrackPosition p)
        {
            var set = Tracks[p.Track].GetKinkedPointSet();
            var i = set.GetPointIndexForSpan(p.Offset);
            i = Math.Max(0, Math.Min(set.points.Length - 1, i));
            return (Vector3)set.points[i].position + WorldMover.currentMove;
        }

        /// <summary>A name for the player: the yard track's ID, or "main line".</summary>
        public string Describe(int track)
        {
            var rail = Tracks[track];
            try
            {
                var logic = rail.LogicTrack();
                if (logic != null && logic.ID != null && !logic.ID.IsGeneric())
                    return logic.ID.FullDisplayID;
            }
            catch (Exception)
            {
                // Mapify maps and odd tracks may have no logic track.
            }
            return "main line";
        }
    }
}
