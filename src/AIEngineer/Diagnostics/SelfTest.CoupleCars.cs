using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Game;
using AIEngineer.UI.Tablet;
using DV.ThingTypes;
using DV.ThingTypes.TransitionHelpers;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    internal static partial class SelfTest
    {
        // Queue the whole row before the first pickup, as on the tablet. The other
        // approach marks must move when the newly coupled cars cover them.
        private static IEnumerator SameTrackPickups(Session nearby, bool job = false)
        {
            var name = job ? "jobgap: automatic pickups stay on the siding while a later order waits"
                : "samecut: three queued cuts without leaving the track or reversing";
            var world = Host.World;
            world.ScanCars();
            var at = Dispatch.MapPosition(nearby.Loco);
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var cars = new List<TrainCar>();
            NamedTrack siding = null;
            foreach (var t in Dispatch.Yards(world.Network, at).Take(4).SelectMany(y => y.Tracks)
                .Where(t => t.Length >= 160 && !world.Occupancy.IsOccupied(t.Track, int.MinValue))
                .OrderBy(t => (t.Middle - at).sqrMagnitude))
            {
                foreach (var offset in new[] { 25, 66, 87, 108 })
                {
                    var engine = cars.Count == 0;
                    var added = CarSpawner.Instance.SpawnCarTypesOnTrackStrict(
                        new List<TrainCarLivery> { engine ? Livery("LocoDE2") : flat },
                        world.Network.Tracks[t.Track], true, true, offset, flipTrainConsist: engine);
                    if (added == null || added.Count == 0)
                        break;
                    cars.Add(added[0]);
                }
                if (cars.Count == 4)
                {
                    siding = t;
                    break;
                }
                if (cars.Count > 0)
                    yield return ClearSpawned(cars);
                cars.Clear();
            }
            if (siding == null)
            {
                Fail(name, "couldn't place a DE2 and three separate cuts on a free yard track");
                yield break;
            }
            var loco = cars[0];
            yield return new WaitForSeconds(2);
            DV.Simulation.Controllers.StartupHelper.Startup(loco);
            yield return new WaitForSeconds(5);
            world.ScanCars();
            var s = Host.SessionFor(loco, true);
            var cuts = Dispatch.Cuts(world, Dispatch.MapPosition(loco), 300, loco.trainset);
            var row = cars.Skip(1).Select(car => cuts.Find(c => c.Set.cars.Contains(car))).ToList();
            if (s == null || row.Any(c => c == null || c.Cars != 1))
            {
                Fail(name, $"expected three separate cuts on {siding.Id}");
                yield return ClearSpawned(cars);
                yield break;
            }
            var gaps = row.Skip(1).Select((cut, i) =>
                cut.Ends.Min(e => e.Position.Offset) - row[i].Ends.Max(e => e.Position.Offset)).ToArray();
            Line($"samecut: {siding.Id}, gaps {gaps[0]:F1} m and {gaps[1]:F1} m");
            var orders = new List<Waypoint>();
            Waypoint later = null;
            DV.Logic.Job.Job haul = null;
            if (job)
            {
                // The planner has started, but no move has reached the queue yet.
                var station = StationController.allStations.Find(c => c != null && c.stationInfo?.YardID == siding.YardId);
                var to = Dispatch.Yards(world.Network, at).Find(y => y.Id == siding.YardId)?.Tracks
                    .Find(t => t.Track != siding.Track && t.Length >= 100 && !world.Occupancy.IsOccupied(t.Track, int.MinValue));
                if (station == null || to == null)
                {
                    Fail(name, $"no free destination for a haul from {siding.Id}");
                    yield return ClearSpawned(cars);
                    yield break;
                }
                haul = MakeHaul(world, station, cars.Skip(1).ToList(), siding, to);
                var chosen = TabletUi.Chosen;
                TabletUi.Chosen = loco;
                TabletMap.WorkJobs(world, new List<DV.Logic.Job.Job> { haul }, queue: false);
                TabletUi.Chosen = chosen;
                if (s.Jobs?.Planning == true && s.Engineer.Queue.Count == 0)
                {
                    later = new Waypoint(s.Read().EndA);
                    s.GiveOrder(later, true);
                    var wait = Time.time;
                    while (s.Jobs?.Planning == true && Time.time - wait < 15)
                        yield return null;
                    orders.AddRange(s.Engineer.Queue.Where(o => o.Action == WaypointAction.Couple));
                }
                Check("jobgap: pickups scheduled ahead of the appended stop", later != null && s.Jobs != null
                    && orders.Count == 3 && s.Engineer.Queue.LastOrDefault() == later,
                    $"{haul.ID} from {siding.Id} to {to.Id}, {orders.Count} pickups, status '{s.Engineer.Status}'");
            }
            else
            {
                foreach (var cut in row)
                    orders.Add(Dispatch.PickUp(s, world, cut, queue: orders.Count > 0));
            }

            var startedAt = Time.time;
            var farthest = 0.0;
            var retreat = 0.0;
            var joined = 0;
            var stayed = true;
            var reversed = false;
            while (orders.Count > 0 && Time.time - startedAt < 180 && s.Engineer.Mode == EngineerMode.Waypoints && s.Engineer.Queue.Count > 0)
            {
                yield return new WaitForSeconds(0.2f);
                var state = s.Read();
                stayed &= state.OnTrack && state.EndA.Track == siding.Track && state.EndB.Track == siding.Track;
                var rear = System.Math.Min(state.EndA.Offset, state.EndB.Offset);
                farthest = System.Math.Max(farthest, rear);
                retreat = System.Math.Max(retreat, farthest - rear);
                reversed |= s.Engineer.Route != null && s.Engineer.Route.Reversals > 0;
                if (state.CarCount - 1 != joined)
                {
                    joined = state.CarCount - 1;
                    Line($"samecut: joined {joined} at {rear:F1} m after {Time.time - startedAt:F1} s");
                }
                if (!stayed || reversed || retreat > 1 || orders.All(o => o.Outcome == OrderOutcome.Done))
                    break;
            }
            var complete = orders.Count == 3 && orders.All(o => o.Outcome == OrderOutcome.Done) && cars.All(c => c.trainset == loco.trainset)
                && (!job || (s.Jobs != null && later?.Outcome == OrderOutcome.None && s.Engineer.Queue.LastOrDefault() == later));
            Check(name, stayed && !reversed && retreat <= 1 && gaps.All(g => g > 0 && g < 15) && complete,
                $"{siding.Id}, {joined} joined, stayed={stayed}, planned reversal={reversed}, max retreat={retreat:F2} m, " +
                $"outcomes {string.Join(", ", orders.Select(o => o.Outcome))}, status '{s.Engineer.Status}'");
            if (complete && !job)
                yield return UndoAfterCut(s, cars);
            s.Stop(secure: true);
            if (haul != null)
                DV.Utils.SingletonBehaviour<DV.Logic.Job.JobsManager>.Instance.AbandonJob(haul);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator UndoAfterCut(Session s, List<TrainCar> cars)
        {
            var chosen = TabletUi.Chosen;
            TabletUi.Chosen = s.Loco;
            try
            {
                var position = s.Read().EndA;
                var leave = new Waypoint(position, WaypointAction.Uncouple) { Here = true, CarCount = 1 };
                var later = new Waypoint(position);
                s.GiveOrder(leave, false);
                TabletUi.Order("Stop", true, session => session.GiveOrder(later, true));
                var start = Time.time;
                while (leave.Outcome == OrderOutcome.None && Time.time - start < 15)
                    yield return null;
                var undone = TabletUi.UndoForTest();
                yield return new WaitForSeconds(4);
                var set = s.Loco.trainset;
                Check("samecut: tablet undo after leaving one car", undone && leave.Outcome == OrderOutcome.Done
                    && s.Engineer.Queue.Count == 0 && set.cars.Count == 3 && cars[2].trainset == set && cars[3].trainset != set,
                    $"leave {leave.Outcome}, undo {undone}, {set.cars.Count} vehicles still together, {s.Engineer.Queue.Count} pending");
            }
            finally
            {
                TabletUi.Chosen = chosen;
            }
        }

        private static IEnumerator CoupleCarsPart(Session s)
        {
            const string name = "couplecars: with a car on, the next cut couples to the car, nearby";
            var world = Host.World;
            world.ScanCars();
            var state = s.Read();
            var at = Dispatch.MapPosition(s.Loco);
            var tracks = new List<NamedTrack>();
            foreach (var yard in Dispatch.Yards(world.Network, at).Take(4))
            {
                tracks.Clear();
                foreach (var track in yard.Tracks.OrderBy(t => t.Length))
                {
                    if (track.Length < 100 || world.Occupancy.IsOccupied(track.Track, state.Owner))
                        continue;
                    var route = RouteTo(state, OrderGoals.OnTrack(world.Graph, track.Track, state.Length + 60));
                    if (route == null || route.Length > 3000)
                        continue;
                    tracks.Add(track);
                    if (tracks.Count == 2)
                        break;
                }
                if (tracks.Count == 2)
                    break;
            }
            if (tracks.Count < 2)
            {
                Line($"SKIP {name}: no yard within four with two free tracks of 100 m in reach");
                yield break;
            }
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var one = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { flat }, new List<bool> { false }, world.Network.Tracks[tracks[0].Track], true, true);
            var two = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { flat, flat }, new List<bool> { false, false }, world.Network.Tracks[tracks[1].Track], true, true);
            if (one == null || one.Count < 1 || two == null || two.Count < 2)
            {
                Fail(name, $"couldn't spawn the cars on {tracks[0].Id} and {tracks[1].Id}");
                yield break;
            }
            var spawned = one.Concat(two).ToList();
            yield return new WaitForSeconds(5);
            world.ScanCars();
            var cutOne = Dispatch.Cuts(world, at, 5000, s.Loco.trainset).Find(c => c.Set.cars.Contains(one[0]));
            if (cutOne == null)
            {
                Fail(name, $"the car on {tracks[0].Id} isn't listed");
                yield return ClearSpawned(spawned);
                yield break;
            }
            Line($"couplecars: a car on {tracks[0].Id}, then 2 on {tracks[1].Id}");
            Dispatch.PickUp(s, world, cutOne, queue: false);
            yield return UntilQueueEmpty(s, "couplecars first", 900);
            if (one[0].trainset != s.Loco.trainset)
            {
                Fail(name, $"the loco didn't couple to the car on {tracks[0].Id}: status '{s.Engineer.Status}'");
                yield return ClearSpawned(spawned);
                yield break;
            }
            world.ScanCars();
            var cutTwo = Dispatch.Cuts(world, Dispatch.MapPosition(s.Loco), 5000, s.Loco.trainset).Find(c => c.Set.cars.Contains(two[0]));
            if (cutTwo == null)
            {
                Fail(name, $"the cars on {tracks[1].Id} aren't listed");
                yield return ClearSpawned(spawned);
                yield break;
            }
            // #335: the second cut is chained together with its air hoses apart.
            var joint = two[0].frontCoupler.coupledTo?.train == two[1] ? two[0].frontCoupler : two[0].rearCoupler;
            var mate = joint.coupledTo;
            if (mate == null || mate.train != two[1])
            {
                Fail(name, "second cut wasn't mechanically coupled");
                yield return ClearSpawned(spawned);
                yield break;
            }
            joint.IsCockOpen = mate.IsCockOpen = false;
            if (joint.hoseAndCock.IsHoseConnected)
                joint.DisconnectAirHose(playAudio: false);
            // As the tablet gives it: the end by the default, back first.
            var pickup = Dispatch.PickUp(s, world, cutTwo, queue: false);
            var last = s.Loco.transform.position;
            float travelled = 0, elapsed = 0;
            var reversals = -1;
            while (elapsed < 900 && s.Engineer.Queue.Count > 0 && s.Engineer.Mode == EngineerMode.Waypoints)
            {
                yield return new WaitForSeconds(1);
                elapsed += 1;
                travelled += Vector3.Distance(s.Loco.transform.position, last);
                last = s.Loco.transform.position;
                if (reversals < 0 && s.Engineer.Route != null)
                    reversals = s.Engineer.Route.Reversals;
                if ((int)elapsed % 15 == 0)
                    Trace(s, "couplecars", elapsed);
            }
            bool Theirs(TrainCar c) => c != null && two.Contains(c);
            var loco = s.Loco;
            var toLoco = Theirs(loco.frontCoupler.coupledTo?.train) || Theirs(loco.rearCoupler.coupledTo?.train);
            var toCar = Theirs(one[0].frontCoupler.coupledTo?.train) || Theirs(one[0].rearCoupler.coupledTo?.train);
            Check("couplecars: air through the picked-up cut", joint.coupledTo == mate
                && joint.hoseAndCock.connectedTo == mate.hoseAndCock && joint.hoseAndCock.IsFullyConnected,
                "the second cut started with a disconnected hose and both angle cocks shut");
            Check(name, toCar && !toLoco && travelled < 1500,
                $"the cut coupled to {(toCar ? "the car" : toLoco ? "the LOCO" : "nothing")} after {travelled:F0} m, {elapsed:F0} s, " +
                $"{reversals} reversal{(reversals == 1 ? "" : "s")} planned; arrival {(pickup.ArrivalMet ? "met" : "not met")}; logged '{s.LastLogged}'; status '{s.Engineer.Status}'");
            yield return ClearSpawned(spawned);
        }
    }
}
