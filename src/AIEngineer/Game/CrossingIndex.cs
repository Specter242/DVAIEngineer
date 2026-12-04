using System;
using System.Collections.Generic;
using AIEngineer.Core.Routing;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AIEngineer.Game
{
    internal sealed class CrossingIndex
    {
        private const float PropTrackProjectionRadius = 22f;
        private const float PlankTrackProjectionRadius = 12f;
        private const double TrackDedupeMeters = 25.0;
        private const float ClusterMergeRadiusSq = 25f * 25f;
        private const double MeshClusterCellMeters = 12.0;
        private const float UnreadableBoundsMaxSpan = 40f;

        private readonly struct TrackCrossing
        {
            public readonly int Id;
            public readonly double Offset;

            public TrackCrossing(int id, double offset)
            {
                Id = id;
                Offset = offset;
            }
        }

        private struct CellAccum
        {
            public double SumX;
            public double SumZ;
            public int Count;
        }

        private readonly Network network;
        private readonly List<TrackCrossing>[] byTrack;
        private readonly HashSet<string> scannedScenes = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(Scene Scene, int ReadyFrame)> pendingScenes = new List<(Scene, int)>();
        private readonly List<(Vector2 Point, int Id)> clusters = new List<(Vector2, int)>();
        private readonly List<GameObject> rootsScratch = new List<GameObject>(64);
        private readonly List<(int Track, double Offset)> nearTracksScratch = new List<(int, double)>(8);
        private readonly Dictionary<long, CellAccum> meshBucketsScratch = new Dictionary<long, CellAccum>();
        private int nextId = 1;
        private bool loggedUnreadableMesh;

        public CrossingIndex(Network network)
        {
            this.network = network;
            byTrack = new List<TrackCrossing>[network.Graph.TrackCount];
        }

        /// <summary>Total distinct physical crossings indexed so far.</summary>
        public int CrossingCount => clusters.Count;

        /// <summary>Total per-track crossing projections indexed so far.</summary>
        public int TrackEntryCount { get; private set; }

        /// <summary>Whether any newly streamed scenes are waiting a couple frames for WorldStreamer origin shift before scanning.</summary>
        public bool HasPending => pendingScenes.Count > 0;

        /// <summary>
        /// Queues a freshly loaded scene to be scanned two frames later, after
        /// WorldStreamer's SceneSplitManager.Start() has applied WorldMover.currentMove.
        /// </summary>
        public void EnqueueScene(Scene scene, int currentFrame)
        {
            if (!scene.IsValid())
                return;
            var name = scene.name;
            if (!string.IsNullOrEmpty(name) && scannedScenes.Contains(name))
                return;
            pendingScenes.Add((scene, currentFrame + 2));
        }

        /// <summary>Scans any queued scenes whose origin shift has settled.</summary>
        public void DrainPendingScenes(int currentFrame)
        {
            for (var i = pendingScenes.Count - 1; i >= 0; i--)
            {
                if (currentFrame < pendingScenes[i].ReadyFrame)
                    continue;
                var scene = pendingScenes[i].Scene;
                pendingScenes.RemoveAt(i);
                ScanScene(scene);
            }
        }

        /// <summary>Scans every currently loaded Unity scene (called once when the network builds).</summary>
        public void ScanLoadedScenes()
        {
            var count = SceneManager.sceneCount;
            for (var i = 0; i < count; i++)
                ScanScene(SceneManager.GetSceneAt(i));
        }

        /// <summary>
        /// Scans one scene for road crossing props and static crossing plank meshes,
        /// indexing each scene name at most once.
        /// </summary>
        public void ScanScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                return;
            var sceneName = scene.name;
            if (!string.IsNullOrEmpty(sceneName) && !scannedScenes.Add(sceneName))
                return;

            rootsScratch.Clear();
            scene.GetRootGameObjects(rootsScratch);
            if (rootsScratch.Count == 0)
                return;

            var shift = WorldMover.currentMove;
            var before = clusters.Count;
            for (var i = 0; i < rootsScratch.Count; i++)
            {
                var root = rootsScratch[i];
                if (root != null)
                    WalkTransform(root.transform, shift);
            }
            rootsScratch.Clear();

            var added = clusters.Count - before;
            if (added > 0 && Main.Settings != null && Main.Settings.LogWhistle)
                Main.Log($"Crossings: +{added} from {sceneName} ({clusters.Count} total, {TrackEntryCount} track entries)");
        }

        private void WalkTransform(Transform t, Vector3 shift)
        {
            var name = t.name;
            if (!string.IsNullOrEmpty(name))
            {
                if (IsCrossingPropName(name))
                {
                    var pos = t.position - shift;
                    AddCandidatePoint(new Vector2(pos.x, pos.z), PropTrackProjectionRadius);
                    // No need to descend into LODs/lamps/arms of a crossing prop already indexed.
                    return;
                }
                if (name.StartsWith("Near_RailCrossingsMesh", StringComparison.OrdinalIgnoreCase))
                {
                    ExtractCombinedMeshCrossings(t, shift);
                    return;
                }
            }
            var childCount = t.childCount;
            for (var i = 0; i < childCount; i++)
                WalkTransform(t.GetChild(i), shift);
        }

        private static bool IsCrossingPropName(string name)
        {
            if (name.IndexOf("_LOD", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return name.StartsWith("LevelCrossingSign", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("RailwayCrossingSignal", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("RailwayCrossingBarrier", StringComparison.OrdinalIgnoreCase);
        }

        private void ExtractCombinedMeshCrossings(Transform t, Vector3 shift)
        {
            var mf = t.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null)
                return;

            if (mesh.isReadable)
            {
                var verts = mesh.vertices;
                if (verts == null || verts.Length == 0)
                    return;
                meshBucketsScratch.Clear();
                var l2w = t.localToWorldMatrix;
                for (var i = 0; i < verts.Length; i++)
                {
                    var wp = l2w.MultiplyPoint3x4(verts[i]) - shift;
                    var cx = (long)Math.Floor(wp.x / MeshClusterCellMeters);
                    var cz = (long)Math.Floor(wp.z / MeshClusterCellMeters);
                    var key = (cx << 32) ^ (uint)(int)cz;
                    meshBucketsScratch.TryGetValue(key, out var acc);
                    acc.SumX += wp.x;
                    acc.SumZ += wp.z;
                    acc.Count++;
                    meshBucketsScratch[key] = acc;
                }
                foreach (var kv in meshBucketsScratch)
                {
                    var acc = kv.Value;
                    if (acc.Count > 0)
                        AddCandidatePoint(new Vector2((float)(acc.SumX / acc.Count), (float)(acc.SumZ / acc.Count)), PlankTrackProjectionRadius);
                }
                meshBucketsScratch.Clear();
                return;
            }

            var mr = t.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                var bounds = mr.bounds;
                if (bounds.size.x < UnreadableBoundsMaxSpan && bounds.size.z < UnreadableBoundsMaxSpan)
                {
                    var center = bounds.center - shift;
                    AddCandidatePoint(new Vector2(center.x, center.z), PropTrackProjectionRadius);
                }
                else if (!loggedUnreadableMesh)
                {
                    loggedUnreadableMesh = true;
                    Main.Log($"Crossings: {t.name} mesh is not readable (bounds {bounds.size.x:F0}x{bounds.size.z:F0} m); relying on crossing signs/barriers");
                }
            }
        }

        /// <summary>Adds a map-coordinate crossing candidate (exposed internally for diagnostics/tests).</summary>
        internal int AddCandidatePoint(Vector2 mapPoint, float projectionRadius = PropTrackProjectionRadius)
        {
            nearTracksScratch.Clear();
            network.FindTracksNear(mapPoint, projectionRadius, nearTracksScratch);
            if (nearTracksScratch.Count == 0)
                return -1;

            var id = -1;
            for (var i = 0; i < clusters.Count; i++)
            {
                var d = clusters[i].Point - mapPoint;
                if (d.sqrMagnitude <= ClusterMergeRadiusSq)
                {
                    id = clusters[i].Id;
                    break;
                }
            }
            if (id < 0)
            {
                id = nextId++;
                clusters.Add((mapPoint, id));
            }

            for (var i = 0; i < nearTracksScratch.Count; i++)
            {
                var (track, offset) = nearTracksScratch[i];
                AddToTrack(track, id, offset);
            }
            nearTracksScratch.Clear();
            return id;
        }

        private void AddToTrack(int track, int id, double offset)
        {
            if (track < 0 || track >= byTrack.Length)
                return;
            var list = byTrack[track];
            if (list == null)
            {
                list = new List<TrackCrossing>(2);
                byTrack[track] = list;
            }
            for (var i = 0; i < list.Count; i++)
            {
                if (Math.Abs(list[i].Offset - offset) <= TrackDedupeMeters)
                    return;
            }
            // Keep sorted by offset.
            var insertAt = list.Count;
            while (insertAt > 0 && list[insertAt - 1].Offset > offset)
                insertAt--;
            list.Insert(insertAt, new TrackCrossing(id, offset));
            TrackEntryCount++;
        }

        /// <summary>
        /// Finds the nearest road crossing strictly ahead of <paramref name="progress"/>
        /// along <paramref name="leg"/> within <paramref name="maxDistance"/> meters (zero allocation).
        /// </summary>
        public bool TryFindNextCrossing(RouteLeg leg, double progress, double maxDistance, out int crossingId, out double distance)
        {
            crossingId = -1;
            distance = double.PositiveInfinity;
            if (leg == null || maxDistance <= 0)
                return false;

            var pieces = leg.Pieces;
            var startPiece = leg.PieceIndexAt(progress);
            for (var i = startPiece; i < pieces.Count; i++)
            {
                var segStart = leg.PieceStart(i);
                if (segStart - progress > maxDistance)
                    break;

                var p = pieces[i];
                if (p.Track < 0 || p.Track >= byTrack.Length)
                    continue;
                var list = byTrack[p.Track];
                if (list == null || list.Count == 0)
                    continue;

                var dir = (int)p.Direction;
                var len = p.Length;
                var foundOnPiece = false;
                for (var c = 0; c < list.Count; c++)
                {
                    var item = list[c];
                    var along = (item.Offset - p.From) * dir;
                    if (along < 0 || along > len)
                        continue;
                    var dist = segStart + along - progress;
                    if (dist > 0 && dist <= maxDistance && dist < distance)
                    {
                        distance = dist;
                        crossingId = item.Id;
                        foundOnPiece = true;
                    }
                }
                if (foundOnPiece)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Finds the nearest station/yard entry ahead of <paramref name="progress"/>
        /// along <paramref name="leg"/> within <paramref name="maxDistance"/> meters (zero allocation).
        /// </summary>
        public static bool TryFindNextStation(RouteLeg leg, double progress, double maxDistance, string[] trackStations, out string station, out double distance)
        {
            station = null;
            distance = double.PositiveInfinity;
            if (leg == null || trackStations == null || maxDistance <= 0)
                return false;

            var pieces = leg.Pieces;
            var startPiece = leg.PieceIndexAt(progress);
            for (var i = startPiece; i < pieces.Count; i++)
            {
                var segStart = leg.PieceStart(i);
                if (segStart - progress > maxDistance)
                    break;

                var p = pieces[i];
                if (p.Track < 0 || p.Track >= trackStations.Length)
                    continue;
                var st = trackStations[p.Track];
                if (string.IsNullOrEmpty(st))
                    continue;

                var dist = segStart - progress;
                if (dist > 0 && dist <= maxDistance)
                {
                    station = st;
                    distance = dist;
                    return true;
                }
            }
            return false;
        }
    }
}
