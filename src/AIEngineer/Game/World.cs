using System;
using System.Collections.Generic;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>
    /// The engineers' view of the world: the network, the switches as they
    /// lie, where every car stands, and which engineer holds which switch.
    /// The game has no interlocking of its own (a switch thrown under a car
    /// splits it), so a switch with a car across its points is never thrown.
    /// </summary>
    internal sealed class World : IEngineerWorld, ISwitchBlockers, ITurntableControl
    {
        /// <summary>A consist faster than this (m/s) counts as moving.</summary>
        internal const float MovingSpeed = 0.3f;

        private readonly OccupancyIndex occupancy = new OccupancyIndex();
        // Who holds each switch, and whether it may be thrown: the rules are the Core's, so a
        // frozen copy answers the same for a plan made off the game's thread.
        private Interlocking interlocking;
        private readonly Dictionary<TrainCar, CarGeometry> geometry = new Dictionary<TrainCar, CarGeometry>();
        private readonly Func<int, int> selectedBranch;

        public World(Network network)
        {
            Network = network;
            occupancy.BeginScan(); // No authority to move until the first successful scan.
            selectedBranch = SelectedBranch;
            interlocking = new Interlocking(network.Graph, occupancy);
        }

        internal readonly DepotClaims DepotClaims = new DepotClaims();
        public Network Network { get; }

        public TrackGraph Graph => Network.Graph;

        public Router Router => Network.Router;

        public OccupancyIndex Occupancy => occupancy;

        public MeetBoard Meets { get; } = new MeetBoard();

        public Func<int, int> SelectedBranchFunc => selectedBranch;

        public bool TryAlign(Waypoint order, TrainState train, ConsistEnd? leader, bool avoid, double maxSpeed)
        {
            var moved = Network.TryAlign(order, train, occupancy, (trial, bridge) =>
            {
                var preview = new FrozenWorld(trial, occupancy, interlocking.Copy(occupancy, trial), LieOf, Time.time);
                return Turntables.UsesBridge(RoutePlanner.Plan(order, train, preview, leader, avoid, maxSpeed: maxSpeed).Route, bridge);
            });
            if (moved)
            {
                // Retire the old connections before any other engineer can plan this tick.
                Network.RefreshTurntables();
                interlocking = interlocking.Copy(occupancy, Graph);
            }
            return moved;
        }

        public int SelectedBranch(int junction)
        {
            var j = Network.Junctions[junction];
            return j != null ? j.selectedBranch : 0;
        }

        public int? SwitchBlocker(int junction, int owner) => interlocking.BlockingOwner(junction, owner, Time.time);

        public bool CanThrow(int junction, int owner) => interlocking.CanThrow(junction, owner, Time.time);

        public bool Jammed(int junction, int owner) => interlocking.Jammed(junction, owner);

        public bool PointsOccupied(int junction) => interlocking.IsFouled(junction);

        public void Throw(int junction, int branch, int owner)
        {
            var j = Network.Junctions[junction];
            if (occupancy.ScanIncomplete || j == null)
                return;
            j.Switch(Junction.SwitchMode.REGULAR, (byte)branch);
            interlocking.Hold(junction, owner, Time.time);
        }

        /// <summary>Hands one train's switch holds on to another: the same train under the new id a coupling or a cut gave it.</summary>
        public void HandOn(int from, int to) => interlocking.HandOn(from, to);

        public void Reserve(int junction, int owner) => interlocking.Reserve(junction, owner, Time.time);

        /// <summary>Whether anything stands across the switch's points, from any train but <paramref name="ignoreOwner"/>'s.</summary>
        public bool IsFouled(int junction, int ignoreOwner = int.MinValue) => interlocking.IsFouled(junction, ignoreOwner);

        /// <summary>
        /// The world as it stands this moment, for a plan worked out on
        /// another thread: the cars as last scanned, how every switch lies,
        /// who holds which. A few hundred values copied; nothing in it is the
        /// game's.
        /// </summary>
        public FrozenWorld Freeze() => new FrozenWorld(Graph, occupancy, interlocking, LieOf, Time.time);

        private int LieOf(int junction)
        {
            var j = Network.Junctions[junction];
            return j != null ? j.selectedBranch : 0;
        }

        /// <summary>
        /// Rebuilds where every car stands: per car, the stretch from coupler
        /// to coupler on its track, or, for a car across a joint, each
        /// bogie's track from the coupler to the joint.
        /// </summary>
        public void ScanCars()
        {
            var next = occupancy.BeginScan();
            TrainCar reading = null;
            try
            {
                var previous = Graph;
                Network.RefreshTurntables();
                if (Graph != previous)
                    interlocking = interlocking.Copy(occupancy, Graph);
                var spawner = CarSpawner.Instance;
                if (spawner == null || spawner.AllCars == null || spawner.AllCars.Count == 0)
                {
                    ScanFailed("car list unavailable");
                    return;
                }
                foreach (var set in Trainset.allSets)
                {
                    if (set?.firstCar != null && set.firstCar.rb != null && Mathf.Abs(set.firstCar.GetForwardSpeed()) > MovingSpeed)
                        next.MarkMoving(set.id);
                }
                foreach (var car in spawner.AllCars)
                {
                    reading = car;
                    if (car == null) // Destroyed Unity object awaiting removal.
                        continue;
                    Exception failure = null;
                    try
                    {
                        if (ScanCar(car, next))
                        {
                            unplaced.Remove(car);
                            continue;
                        }
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                    if (unplaced.Add(car))
                    {
                        var id = car.logicCar != null ? car.ID : car.GetInstanceID().ToString();
                        Main.Warn($"Can't place car {id} precisely ({failure?.GetBaseException().Message ?? "no track spans"}); protecting nearby tracks");
                    }
                    if (!ProtectNearby(car, next))
                    {
                        ScanFailed("no reliable position for an unreadable car", car);
                        return;
                    }
                }
                reading = null;
                interlocking.Expire(Time.time);
                if (++scanCount >= 30 || geometry.Count > spawner.AllCars.Count + 16)
                    PruneGeometry(spawner.AllCars);
            }
            catch (Exception e)
            {
                ScanFailed(scanWarned ? null : $"{(reading != null ? reading.GetInstanceID().ToString() : "car scan")}: {e.GetBaseException().Message}", reading);
                return;
            }
            occupancy.CommitScan();
            Meets.NextScan();
            if (scanWarned)
                Main.Log("Car positions available again");
            scanWarned = scanTold = false;
        }

        /// <summary>How long every train may be held for a car that can't be placed before the player is told which, s.</summary>
        private const float ScanNotice = 10;

        private void ScanFailed(string reason, TrainCar car = null)
        {
            if (!scanWarned)
            {
                scanWarned = true;
                scanFailedAt = Time.unscaledTime;
                Main.Warn($"Holding trains and switches until car positions are available: {reason}");
                return;
            }
            if (scanTold || Time.unscaledTime - scanFailedAt < ScanNotice)
                return;
            scanTold = true;
            Main.Notify("AI engineer: every engineer is holding: the position of "
                + (car != null && car.logicCar != null ? $"{car.ID} can't be read. Rerail or remove it." : "a car can't be read."));
        }

        private readonly HashSet<TrainCar> unplaced = new HashSet<TrainCar>();
        private readonly List<(int Track, double Offset)> nearby = new List<(int Track, double Offset)>();

        private bool ProtectNearby(TrainCar car, OccupancyIndex next)
        {
            var abs = car.transform.position - WorldMover.currentMove;
            if (float.IsNaN(abs.x) || float.IsInfinity(abs.x) || float.IsNaN(abs.z) || float.IsInfinity(abs.z))
                return false;
            // The pivot may be off center. Allow a whole car length plus
            // margin for the simplified map polyline and the ends of curves.
            var radius = 35f;
            if (car.FrontCouplerAnchor != null && car.RearCouplerAnchor != null)
                radius = Mathf.Max(radius, car.InterCouplerDistance + 5f);
            if (!(radius > 0 && radius <= 250))
                return false;
            nearby.Clear();
            Network.FindTracksNear(new Vector2(abs.x, abs.z), radius, nearby);
            return next.ProtectNearby(Graph, nearby, radius);
        }

        private bool scanWarned, scanTold;
        private float scanFailedAt;
        private int scanCount;

        private readonly HashSet<TrainCar> activeCars = new HashSet<TrainCar>();
        private readonly List<TrainCar> deadGeometry = new List<TrainCar>();
        private readonly List<(int Track, double From, double To)> scanSpans = new List<(int, double, double)>();
        private readonly List<(int Track, double From, double To)> bridgeSpans = new List<(int, double, double)>();
        private readonly List<BridgeNode> bridgeNodes = new List<BridgeNode>();

        private struct BridgeNode
        {
            public int Track;
            public TrackEnd Entry;
            public double Dist;
            public int Parent;
            public bool Expanded;
        }

        private void PruneGeometry(List<TrainCar> active)
        {
            scanCount = 0;
            activeCars.Clear();
            if (active != null)
            {
                for (var i = 0; i < active.Count; i++)
                {
                    var c = active[i];
                    if (c != null)
                        activeCars.Add(c);
                }
            }
            deadGeometry.Clear();
            foreach (var key in geometry.Keys)
            {
                if (key == null || !activeCars.Contains(key))
                    deadGeometry.Add(key);
            }
            for (var i = 0; i < deadGeometry.Count; i++)
                geometry.Remove(deadGeometry[i]);
            deadGeometry.Clear();
            foreach (var car in unplaced)
            {
                if (car == null || !activeCars.Contains(car))
                    deadGeometry.Add(car);
            }
            foreach (var car in deadGeometry)
                unplaced.Remove(car);
            deadGeometry.Clear();
            activeCars.Clear();
        }

        internal static bool FiniteSpan(double from, double to) =>
            !double.IsNaN(from) && !double.IsInfinity(from) && !double.IsNaN(to) && !double.IsInfinity(to);

        private bool ScanCar(TrainCar car, OccupancyIndex next)
        {
            var owner = car.trainset?.id ?? car.GetInstanceID();
            if (car.derailed)
            {
                AddDerailed(car, owner, next);
                return true;
            }
            scanSpans.Clear();
            SpansOf(car, scanSpans);
            foreach (var (track, from, to) in scanSpans)
            {
                if (!FiniteSpan(from, to))
                    return false;
                next.Add(track, new OccupiedSpan(from, to, owner));
            }
            return scanSpans.Count > 0;
        }

        /// <summary>
        /// Where a car on the rails stands: the stretch from coupler to
        /// coupler on its track (propagating overhang onto adjacent tracks),
        /// front bogie's track first, and for a car across one or more joints,
        /// each bogie's track plus any intermediate track(s) bridged between
        /// them. Nothing for a derailed car or one not on the network.
        /// </summary>
        public void SpansOf(TrainCar car, List<(int Track, double From, double To)> into)
        {
            if (car == null || car.derailed || car.Bogies == null || car.Bogies.Length < 2)
                return;
            var front = car.FrontBogie;
            var rear = car.RearBogie;
            if (front.track == null || rear.track == null || front.traveller == null || rear.traveller == null)
                return;
            if (!Network.TryGetTrack(front.track, out var ft) || !Network.TryGetTrack(rear.track, out var rt))
                return;
            var g = Geometry(car);
            var fs = front.traveller.Span;
            var rs = rear.traveller.Span;
            var fSign = front.TrackDirectionSign >= 0 ? 1 : -1;
            var rSign = rear.TrackDirectionSign >= 0 ? 1 : -1;
            var ftLen = Graph.Length(ft);
            var rtLen = Graph.Length(rt);

            var rawFront = fs + fSign * g.FrontOverhang;
            var rawRear = rs - rSign * g.RearOverhang;
            // Clamping would turn an infinite reading into a plausible track endpoint.
            if (!FiniteSpan(rawFront, rawRear))
                return;
            var frontCoupler = Clamp(ft, rawFront);
            var rearCoupler = Clamp(rt, rawRear);

            var frontExit = fSign > 0 ? TrackEnd.End : TrackEnd.Start;
            var frontExcess = fSign > 0 ? rawFront - ftLen : -rawFront;
            var rearExit = rSign > 0 ? TrackEnd.Start : TrackEnd.End;
            var rearExcess = rSign > 0 ? -rawRear : rawRear - rtLen;

            if (ft == rt)
            {
                into.Add((ft, frontCoupler, rearCoupler));
                if (frontExcess > 1e-4)
                    AddOverhang(ft, frontExit, frontExcess, into);
                if (rearExcess > 1e-4)
                    AddOverhang(rt, rearExit, rearExcess, into);
                return;
            }
            // Across one or more joints: each bogie's track from its coupler toward the other bogie,
            // plus any intermediate short track(s) between them and any excess coupler overhang.
            var fBridgeExit = fSign > 0 ? TrackEnd.Start : TrackEnd.End;
            var rBridgeExit = rSign > 0 ? TrackEnd.End : TrackEnd.Start;
            into.Add((ft, frontCoupler, Graph.OffsetOf(ft, fBridgeExit)));
            AddBridge(ft, fBridgeExit, rt, rBridgeExit, Math.Max(2.0, car.InterCouplerDistance + 2.0), into);
            into.Add((rt, rearCoupler, Graph.OffsetOf(rt, rBridgeExit)));
            if (frontExcess > 1e-4)
                AddOverhang(ft, frontExit, frontExcess, into);
            if (rearExcess > 1e-4)
                AddOverhang(rt, rearExit, rearExcess, into);
        }

        private bool TryFollowLink(int track, TrackEnd exit, out TrackLink link)
        {
            var links = Graph.Links(track, exit);
            link = default;
            if (links.Length == 0)
                return false;
            if (links.Length == 1)
            {
                link = links[0];
                return true;
            }
            for (var i = 0; i < links.Length; i++)
            {
                var l = links[i];
                if (!l.NeedsJunction || SelectedBranchFunc(l.Junction) == l.Branch)
                {
                    link = l;
                    return true;
                }
            }
            return false;
        }

        private void AddOverhang(int track, TrackEnd exit, double remaining, List<(int Track, double From, double To)> into)
        {
            for (var guard = 0; guard < 16 && remaining > 1e-4; guard++)
            {
                if (!TrackWalker.TryNext(Graph, track, exit, SelectedBranchFunc, out var link, out _))
                    break;
                var next = link.Track;
                var entryOffset = Graph.OffsetOf(next, link.End);
                var dir = link.End.DirectionInto();
                var len = Graph.Length(next);
                if (remaining <= len)
                {
                    into.Add((next, entryOffset, entryOffset + (int)dir * remaining));
                    break;
                }
                var nextExit = dir.ExitEnd();
                into.Add((next, entryOffset, Graph.OffsetOf(next, nextExit)));
                remaining -= len;
                track = next;
                exit = nextExit;
            }
        }

        private void AddBridge(int ft, TrackEnd fExit, int rt, TrackEnd rEnd, double maxDist, List<(int Track, double From, double To)> into)
        {
            var firstLinks = Graph.Links(ft, fExit);
            for (var i = 0; i < firstLinks.Length; i++)
            {
                if (firstLinks[i].Track == rt && firstLinks[i].End == rEnd)
                    return;
            }
            // Fast path: follow single links / selected switch branches from ft toward rt.
            bridgeSpans.Clear();
            var curTrack = ft;
            var curExit = fExit;
            var walked = 0.0;
            for (var step = 0; step < 16; step++)
            {
                if (!TryFollowLink(curTrack, curExit, out var link))
                    break;
                if (link.Track == rt && link.End == rEnd)
                {
                    for (var i = 0; i < bridgeSpans.Count; i++)
                        into.Add(bridgeSpans[i]);
                    return;
                }
                if (link.Track == ft || link.Track == rt)
                    break;
                var len = Graph.Length(link.Track);
                if (walked + len > maxDist)
                    break;
                var nextExit = link.End.Other();
                bridgeSpans.Add((link.Track, Graph.OffsetOf(link.Track, link.End), Graph.OffsetOf(link.Track, nextExit)));
                walked += len;
                curTrack = link.Track;
                curExit = nextExit;
            }
            // Fallback: shortest connecting path within maxDist regardless of switch lie.
            bridgeNodes.Clear();
            for (var i = 0; i < firstLinks.Length; i++)
            {
                var l = firstLinks[i];
                if (l.Track == ft || l.Track == rt)
                    continue;
                var len = Graph.Length(l.Track);
                if (len > maxDist)
                    continue;
                bridgeNodes.Add(new BridgeNode { Track = l.Track, Entry = l.End, Dist = len, Parent = -1 });
            }
            while (true)
            {
                var bestIdx = -1;
                var bestDist = double.PositiveInfinity;
                for (var i = 0; i < bridgeNodes.Count; i++)
                {
                    if (!bridgeNodes[i].Expanded && bridgeNodes[i].Dist < bestDist)
                    {
                        bestDist = bridgeNodes[i].Dist;
                        bestIdx = i;
                    }
                }
                if (bestIdx < 0)
                    return;
                var node = bridgeNodes[bestIdx];
                node.Expanded = true;
                bridgeNodes[bestIdx] = node;
                var nextLinks = Graph.Links(node.Track, node.Entry.Other());
                for (var i = 0; i < nextLinks.Length; i++)
                {
                    var l = nextLinks[i];
                    if (l.Track == rt && l.End == rEnd)
                    {
                        bridgeSpans.Clear();
                        for (var cur = bestIdx; cur >= 0; cur = bridgeNodes[cur].Parent)
                        {
                            var bn = bridgeNodes[cur];
                            bridgeSpans.Add((bn.Track, Graph.OffsetOf(bn.Track, bn.Entry), Graph.OffsetOf(bn.Track, bn.Entry.Other())));
                        }
                        for (var k = bridgeSpans.Count - 1; k >= 0; k--)
                            into.Add(bridgeSpans[k]);
                        return;
                    }
                    if (l.Track == ft || l.Track == rt)
                        continue;
                    var nextDist = node.Dist + Graph.Length(l.Track);
                    if (nextDist > maxDist)
                        continue;
                    var existing = -1;
                    for (var j = 0; j < bridgeNodes.Count; j++)
                    {
                        if (bridgeNodes[j].Track == l.Track && bridgeNodes[j].Entry == l.End)
                        {
                            existing = j;
                            break;
                        }
                    }
                    if (existing >= 0)
                    {
                        if (!bridgeNodes[existing].Expanded && nextDist < bridgeNodes[existing].Dist)
                        {
                            var updated = bridgeNodes[existing];
                            updated.Dist = nextDist;
                            updated.Parent = bestIdx;
                            bridgeNodes[existing] = updated;
                        }
                    }
                    else if (bridgeNodes.Count < 64)
                    {
                        bridgeNodes.Add(new BridgeNode { Track = l.Track, Entry = l.End, Dist = nextDist, Parent = bestIdx });
                    }
                }
            }
        }

        private double Clamp(int track, double offset) => Math.Max(0, Math.Min(Graph.Length(track), offset));

        /// <summary>A derailed car blocks the track it lies nearest, its whole length around where it lies.</summary>
        private void AddDerailed(TrainCar car, int owner, OccupancyIndex next)
        {
            var abs = car.transform.position - WorldMover.currentMove;
            if (!Network.TryFindNearest(new Vector2(abs.x, abs.z), 12f, out var p, out _))
                return;
            var half = car.InterCouplerDistance / 2 + 1;
            next.Add(p.Track, new OccupiedSpan(Clamp(p.Track, p.Offset - half), Clamp(p.Track, p.Offset + half), owner));
        }

        /// <summary>A consist's outer coupler on the network, and the direction out of the consist there.</summary>
        public bool TryPlace(Coupler coupler, out TrackPosition position, out TrackDirection outward)
        {
            position = default;
            outward = TrackDirection.Forward;
            var car = coupler.train;
            var bogie = coupler.isFrontCoupler ? car.FrontBogie : car.RearBogie;
            if (bogie == null || bogie.track == null || bogie.traveller == null || !Network.TryGetTrack(bogie.track, out var track))
                return false;
            var sign = bogie.TrackDirectionSign >= 0 ? TrackDirection.Forward : TrackDirection.Backward;
            var dir = coupler.isFrontCoupler ? sign : sign.Reverse();
            var geometry = Geometry(car);
            var overhang = coupler.isFrontCoupler ? geometry.FrontOverhang : geometry.RearOverhang;
            var at = new TrackPosition(track, Math.Max(0, Math.Min(Graph.Length(track), bogie.traveller.Span)));
            position = TrackWalker.Advance(Graph, at, dir, overhang, SelectedBranchFunc, out outward);
            return true;
        }

        public void Forget(TrainCar car) => geometry.Remove(car);

        /// <summary>A car's coupler overhangs beyond its outer bogies, measured once.</summary>
        public CarGeometry Geometry(TrainCar car)
        {
            if (geometry.TryGetValue(car, out var g))
                return g;
            var t = car.transform;
            var frontZ = t.InverseTransformPoint(car.FrontBogie.transform.position).z;
            var rearZ = t.InverseTransformPoint(car.RearBogie.transform.position).z;
            g = new CarGeometry(
                Math.Max(0f, car.PivotToFrontCouplerZOffset - frontZ),
                Math.Max(0f, rearZ - car.PivotToRearCouplerZOffset));
            geometry[car] = g;
            return g;
        }
    }

    internal readonly struct CarGeometry
    {
        public readonly float FrontOverhang;
        public readonly float RearOverhang;

        public CarGeometry(float front, float rear)
        {
            FrontOverhang = front;
            RearOverhang = rear;
        }
    }
}
