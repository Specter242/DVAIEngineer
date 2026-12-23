#if !PUBLIC_RELEASE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using AIEngineer.Game;
using DV.Logic.Job;
using DV.MultipleUnit;
using DV.ThingTypes;
using DV.ThingTypes.TransitionHelpers;
using DV.Utils;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    /// <summary>
    /// The awkward cases of the 0.21 fixes: a compressor that builds nothing ("noair"), a helper's MU partner
    /// ("mupartner"), protection easing the throttle with the player riding behind ("eased"), a saved job whose
    /// delivered cars are still coupled ("delivered") and cars put in a yard sort's way ("sortheld").
    /// </summary>
    internal static partial class SelfTest
    {
        /// <summary>A DE2 on a grade whose reservoir won't fill: it says so once and keeps its hand brake, then goes once the air builds.</summary>
        private static IEnumerator NoAirPart()
        {
            const string stays = "no air builds: says so and stays on its hand brake";
            const string goes = "no air builds: goes once the reservoir fills";
            var world = Host.World;
            world.ScanCars();
            var slope = Climbs(world).FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.022 && c.Length >= 342);
            if (slope != null)
                yield return BuildTrain(world, slope, new[] { "LocoDE2" }, 0, false, false);
            var cars = slope != null ? builtCars : null;
            var loco = cars?.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(stays, "couldn't place the loco");
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            var refused = s.Pause();
            yield return new WaitForSeconds(3);
            var overrider = loco.SimController.controlsOverrider;
            var brakes = loco.brakeSystem;
            overrider.PowerOff?.Set(1f);
            for (var w = 0; w < 25 && s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1);
            brakes.SetMainReservoirPressure(1f);
            yield return new WaitForSeconds(5);
            var parked = brakes.handbrakePosition >= 0.95f;
            foreach (var fuse in loco.SimController.SimulationFlow.AllFuses)
                fuse.ChangeState(true);
            overrider.Starter?.Set(1f);
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
            {
                brakes.SetMainReservoirPressure(1f);
                yield return new WaitForSeconds(1);
            }
            overrider.Starter?.Set(0f);
            brakes.SetMainReservoirPressure(1f);
            Main.LastNotified = null;
            s.Resume();
            s.SetRoad(true, 20 / 3.6);
            var stood = loco.transform.position - WorldMover.currentMove;
            var toldAt = -1f;
            var told = 0;
            var leastHandbrake = 1f;
            var said = false;
            for (var t = 0f; t < 100; t += 0.25f)
            {
                brakes.SetMainReservoirPressure(2f);
                yield return new WaitForSeconds(0.25f);
                if ((Main.LastNotified ?? "").Contains("main reservoir isn't filling"))
                {
                    told++;
                    if (toldAt < 0)
                        toldAt = t;
                    Main.LastNotified = null;
                }
                leastHandbrake = Mathf.Min(leastHandbrake, brakes.handbrakePosition);
                said |= (s.Engineer.Status ?? "").StartsWith("No air building", StringComparison.Ordinal);
            }
            var moved = Vector3.Distance(loco.transform.position - WorldMover.currentMove, stood);
            Check(stays, refused == null && parked && s.Controls.EngineRunning && told == 1 && said && leastHandbrake >= 0.95f && moved < 0.5f,
                string.Format(CultureInfo.InvariantCulture, "{0} {1:P2}: hand brake on as it was held {2}, {3:F2} at least with the engine running {4}; told {5} times, first after {6:F0} s; status shown {7}; moved {8:F2} m in 100 s",
                    slope.Name, slope.Grade, parked, leastHandbrake, s.Controls.EngineRunning, told, toldAt, said, moved));

            var releasedAt = -1f;
            float run = 0, elapsed = 0, back = 0;
            while (elapsed < 240 && run < 20)
            {
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
                if (releasedAt < 0 && brakes.handbrakePosition < 0.95f)
                    releasedAt = brakes.mainReservoirPressure;
                run += Mathf.Max(0, loco.GetForwardSpeed()) * 0.5f;
                back += Mathf.Max(0, -loco.GetForwardSpeed()) * 0.5f;
            }
            Check(goes, run >= 20 && releasedAt >= 5.8f && back < 1f,
                string.Format(CultureInfo.InvariantCulture, "let its hand brake off at {0:F1} bar on the gauge; {1:F1} m on, {2:F2} m back in {3:F0} s; '{4}'",
                    releasedAt - 1f, run, back, elapsed, s.Engineer.Status));
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        /// <summary>A helper with a second DE2 on its MU cable: the partner's brake valve goes back as it stood, however the two part.</summary>
        private static IEnumerator MuPartnerPart()
        {
            const string set = "helper's MU partner: ";
            var world = Host.World;
            world.ScanCars();
            var level = LevelTracks(world).FirstOrDefault();
            if (level == null)
            {
                Fail(set + "set up", "no level track clear");
                yield break;
            }
            PlayerManager.TeleportPlayer(level.Middle + Vector3.right * 12 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(10);
            var cars = SpawnTestTrain(new List<TrainCarLivery> { Livery("LocoS060"), Livery("LocoDE2"), Livery("LocoDE2") },
                world.Network.Tracks[level.Track], level.Length / 2, false);
            if (cars == null || cars.Count != 3)
            {
                Fail(set + "set up", $"couldn't spawn the locos on {level.Name}");
                yield return ClearSpawned(cars ?? new List<TrainCar>());
                yield break;
            }
            yield return new WaitForSeconds(2);
            CoupleEveryCar(cars);
            yield return new WaitForSeconds(4);
            CoupleEveryCar(cars);
            var lead = cars.First(c => c.carLivery.id == "LocoS060");
            var helper = cars.First(c => c != lead && (c.frontCoupler.coupledTo?.train == lead || c.rearCoupler.coupledTo?.train == lead));
            var partner = cars.First(c => c != lead && c != helper);
            var joint = helper.frontCoupler.coupledTo?.train == partner ? helper.frontCoupler : helper.rearCoupler;
            if (joint.coupledTo?.train != partner)
            {
                Fail(set + "set up", "the two DE2s didn't couple");
                yield return ClearSpawned(cars);
                yield break;
            }
            if (!MultipleUnitLink.AreLinked(helper, partner))
                MultipleUnitModule.ConnectCablesOfConnectedCouplersIfMultipleUnitSupported(joint, joint.coupledTo);
            lead.brakeSystem.SetHandbrakePosition(1f);
            DV.Simulation.Controllers.StartupHelper.Startup(helper);
            yield return new WaitForSeconds(10);
            world.ScanCars();
            var own = helper.SimController.controlsOverrider.BrakeCutout;
            var other = partner.SimController.controlsOverrider.BrakeCutout;
            var reader = partner.SimController.controlsOverrider.EngineOnReader;

            // Shut down, its valve cut out: started for the job, and left cut out after.
            partner.SimController.controlsOverrider.PowerOff?.Set(1f);
            for (var w = 0; w < 25 && reader.IsOn; w++)
                yield return new WaitForSeconds(1);
            var wasOff = !reader.IsOn;
            own.Set(1f);
            other.Set(0f);
            yield return new WaitForSeconds(1);
            var s = Host.SessionFor(helper, true);
            var why = s.SetHelper(lead);
            for (var w = 0; w < 45 && !reader.IsOn; w++)
                yield return new WaitForSeconds(1);
            // Past the starter's own hold, which cuts a valve in.
            yield return new WaitForSeconds(12);
            var started = reader.IsOn;
            var during = (own.Value, other.Value);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            Check(set + "started, then its valve left cut out as it was", MultipleUnitLink.AreLinked(helper, partner) && wasOff && why == null && started
                    && during.Item1 < 0.05f && during.Item2 < 0.05f && own.Value > 0.95f && other.Value < 0.05f,
                string.Format(CultureInfo.InvariantCulture, "engine off before {0}, started {1}; refused '{2}'; valves while helping {3:F1} and {4:F1}, after {5:F1} and {6:F1} (1 in, 0 out)",
                    wasOff, started, why, during.Item1, during.Item2, own.Value, other.Value));

            // Its valve in: uncoupled from the helper in the middle of the job, it is a loco with its own brakes again.
            other.Set(1f);
            yield return new WaitForSeconds(1);
            why = s.SetHelper(lead);
            yield return new WaitForSeconds(6);
            during = (own.Value, other.Value);
            partner.brakeSystem.SetHandbrakePosition(1f);
            var across = joint.coupledTo;
            CouplerLogic.Uncouple(joint, applyHandbrakeToUncoupledCar: false);
            MultipleUnitModule.DisconnectCablesIfMultipleUnitSupported(joint.train, joint.isFrontCoupler, !joint.isFrontCoupler);
            if (across != null)
                MultipleUnitModule.DisconnectCablesIfMultipleUnitSupported(across.train, across.isFrontCoupler, !across.isFrontCoupler);
            yield return new WaitForSeconds(5);
            var stillHelping = s.Engineer.Mode == EngineerMode.Helper;
            var parted = partner.trainset != helper.trainset;
            var after = (own.Value, other.Value);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            Check(set + "uncoupled, its valve is cut in again and the helper's stays out", why == null && during.Item1 < 0.05f && during.Item2 < 0.05f
                    && parted && stillHelping && after.Item1 < 0.05f && after.Item2 > 0.95f && own.Value > 0.95f,
                string.Format(CultureInfo.InvariantCulture, "refused '{0}'; valves while helping {1:F1} and {2:F1}; parted {3}, still helping {4}, valves {5:F1} and {6:F1}; the helper's after it stood down {7:F1}",
                    why, during.Item1, during.Item2, parted, stillHelping, after.Item1, after.Item2, own.Value));
            yield return ClearSpawned(cars);
        }

        /// <summary>The throttle eased (as protection gear does) while the player rides in the caboose: the engineer follows it and stays on.</summary>
        private static IEnumerator EasedPart()
        {
            const string name = "throttle eased by another: ";
            var world = Host.World;
            world.ScanCars();
            var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 1500);
            var caboose = DV.Globals.G.Types.Liveries.FirstOrDefault(l => CarTypes.IsCaboose(l));
            if (level == null || caboose == null)
            {
                Fail(name + "set up", "no long level track, or no caboose");
                yield break;
            }
            yield return BuildTrain(world, level, new[] { "LocoDE2" }, 6, false, true);
            var cars = builtCars;
            var loco = cars?.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name + "set up", "couldn't place the train");
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            var rides = cars.First(c => !c.IsLoco);
            var throttle = loco.SimController.controlsOverrider.Throttle;
            s.SetRoad(true, 60 / 3.6);
            for (var w = 0; w < 180 && (loco.GetForwardSpeed() < 1.5f || throttle.Value < 0.36f); w++)
                yield return new WaitForSeconds(1);
            PlayerManager.TeleportPlayerToCar(rides);
            yield return new WaitForSeconds(3);
            var aboard = PlayerManager.Car;
            var eased = 0;
            var kept = true;
            var highest = 0f;
            var detail = "";
            for (var i = 0; i < 3 && kept; i++)
            {
                // Three notches: less, just after the engineer's own hand, is read as the lever settling.
                for (var w = 0; w < 40 && throttle.Value < 0.36f; w++)
                    yield return new WaitForSeconds(0.5f);
                var was = throttle.Value;
                var to = Mathf.Max(0f, was - 0.28f);
                if (was < 0.35f)
                    break;
                throttle.Set(to);
                eased++;
                for (var t = 0f; t < 2.5f; t += 0.25f)
                {
                    yield return new WaitForSeconds(0.25f);
                    highest = Mathf.Max(highest, throttle.Value - to);
                }
                kept = s.Engineer.Mode == EngineerMode.Road;
                detail += string.Format(CultureInfo.InvariantCulture, "{0:F2} to {1:F2}, {2:F2} after 2.5 s; ", was, to, throttle.Value);
                yield return new WaitForSeconds(4);
            }
            var v = loco.GetForwardSpeed() * 3.6f;
            for (var w = 0; w < 30 && loco.GetForwardSpeed() * 3.6f < v + 3; w++)
                yield return new WaitForSeconds(1);
            Check(name + "riding behind, the engineer follows it and carries on", aboard == rides && eased == 3 && kept && s.Engineer.Mode == EngineerMode.Road
                    && highest < 0.1f && loco.GetForwardSpeed() * 3.6f >= v + 3,
                string.Format(CultureInfo.InvariantCulture, "player in {0} ({1}); eased {2} times: {3}engineer {4}; {5:F0} km/h after easing, {6:F0} km/h later; told '{7}'",
                    aboard?.ID, aboard?.carLivery?.id, eased, detail, s.Engineer.Mode, v, loco.GetForwardSpeed() * 3.6f, kept ? "" : Main.LastNotified));

            // Any other lever moved while aboard is still the player's hand.
            if (s.Engineer.Mode != EngineerMode.Off)
            {
                Main.LastNotified = null;
                loco.SimController.controlsOverrider.IndependentBrake.Set(0.7f);
                yield return new WaitForSeconds(3);
                Check(name + "a brake lever moved still hands back", s.Engineer.Mode == EngineerMode.Off, $"engineer {s.Engineer.Mode}; told '{Main.LastNotified}'");
            }
            s = Host.SessionFor(loco, true);
            // Back the way it came: the track ahead is mostly used up.
            s.SetRoad(false, 60 / 3.6);
            PlayerManager.TeleportPlayerToCar(loco);
            yield return new WaitForSeconds(6);
            for (var w = 0; w < 180 && throttle.Value < 0.36f; w++)
                yield return new WaitForSeconds(1);
            var before = s.Engineer.Mode;
            var at = throttle.Value;
            throttle.Set(Mathf.Max(0f, at - 0.28f));
            yield return new WaitForSeconds(3);
            Check(name + "in the cab it is the player's hand", before == EngineerMode.Road && at >= 0.3f && s.Engineer.Mode == EngineerMode.Off,
                string.Format(CultureInfo.InvariantCulture, "engineer {0}, then {1}; throttle {2:F2}; told '{3}'", before, s.Engineer.Mode, at, Main.LastNotified));
            PlayerManager.TeleportPlayer(loco.transform.position + loco.transform.right * 15 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        /// <summary>A job held with its cars delivered but still coupled, saved: resuming it is refused, and says why.</summary>
        private static IEnumerator DeliveredPart(Session s)
        {
            const string name = "delivered, still coupled: ";
            var world = Host.World;
            world.ScanCars();
            FindHaul(s, out var station, out var from, out var to);
            if (station == null)
            {
                Fail(name + "set up", "no station with two free tracks in reach");
                yield break;
            }
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var flats = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { flat, flat }, new List<bool> { false, false },
                world.Network.Tracks[from.Track], true, true);
            if (flats == null || flats.Count < 2)
            {
                Fail(name + "set up", $"couldn't spawn the flatcars on {from.Id}");
                yield break;
            }
            Remember(flats);
            yield return new WaitForSeconds(5);
            world.ScanCars();
            var job = MakeHaul(world, station, flats, from, to);
            var run = JobRun.Start(s, world, new List<JobView> { Jobs.Read(world, job) }, queue: false, Arrival.BackFirst, out var problems);
            if (run == null)
            {
                Fail(name + "set up", "the run didn't start: " + string.Join("; ", problems));
                yield return ClearCars(s, flats);
                yield break;
            }
            var there = world.Network.Tracks[to.Track].LogicTrack();
            bool OnIt() => flats.All(c => c != null && c.trainset == s.Loco.trainset && c.logicCar?.CurrentTrack == there);
            var elapsed = 0f;
            while (elapsed < 900 && s.Jobs != null && !OnIt())
            {
                yield return new WaitForSeconds(0.2f);
                elapsed += 0.2f;
            }
            var held = s.Pause();
            for (var w = 0; w < 60 && Mathf.Abs(s.Loco.GetForwardSpeed()) > 0.02f; w++)
                yield return new WaitForSeconds(1);
            yield return new WaitForSeconds(2);
            foreach (var c in flats)
                c.brakeSystem.SetHandbrakePosition(1f);
            yield return new WaitForSeconds(2);
            var delivered = OnIt() && Jobs.Read(world, job).Delivered;
            AssignmentSaves.SaveAndReadBack();
            var draft = AssignmentSaves.Pending.FirstOrDefault(d => d.Loco == s.Loco.CarGUID);
            Check(name + "saved with its cars", held == null && delivered && draft != null && draft.Blocked == null && draft.Held
                    && draft.Current?.Length == 1 && draft.Current[0].Cars.Length == 2,
                $"held after {elapsed:F0} s {held ?? "yes"}; delivered by the game's check and coupled {delivered}; draft {draft?.Summary ?? "none"}, {draft?.Blocked ?? "not blocked"}, cars kept {draft?.Current?.FirstOrDefault()?.Cars.Length}");
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            if (draft != null)
            {
                var resumed = AssignmentSaves.Resume(draft);
                Check(name + "not resumed over them", !resumed && (draft.Problem ?? "").Contains("is delivered. Uncouple its cars") && s.Jobs == null
                        && s.Engineer.Mode != EngineerMode.Waypoints && AssignmentSaves.Pending.Contains(draft),
                    $"resumed {resumed}; '{draft.Problem}'; engineer {s.Engineer.Mode}, draft kept {AssignmentSaves.Pending.Contains(draft)}");
                AssignmentSaves.Discard(draft);
            }
            foreach (var c in flats)
                foreach (var end in new[] { c.frontCoupler, c.rearCoupler })
                    if (end.coupledTo != null && !flats.Contains(end.coupledTo.train))
                        CouplerLogic.Uncouple(end, applyHandbrakeToUncoupledCar: false);
            yield return new WaitForSeconds(2);
            if (job.State == JobState.InProgress)
                SingletonBehaviour<JobsManager>.Instance.AbandonJob(job);
            yield return ClearCars(s, flats);
        }

        /// <summary>
        /// Two jobs' flatcars mixed on one track of a yard, sorted by job; once the loco is on its way to them,
        /// something is left in front of them: a flatcar, which the sort can take along, then a braked DE2, which it can't.
        /// </summary>
        private static IEnumerator SortHeldPart(Session s)
        {
            yield return SortHeld(s, "a flatcar left in the way", false);
            yield return SortHeld(s, "a loco left in the way", true);
        }

        private static IEnumerator SortHeld(Session near, string what, bool byLoco)
        {
            var name = "yard sort, " + what;
            var world = Host.World;
            world.ScanCars();
            var at = Dispatch.MapPosition(near.Loco);
            SortableBowl bowl = null;
            StationController station = null;
            List<NamedTrack> free = null;
            foreach (var yard in Dispatch.Yards(world.Network, at).Take(8))
            {
                var st = StationController.allStations?.Find(c => c != null && c.stationInfo != null && c.stationInfo.YardID == yard.Id);
                var b = st == null ? null : yard.Tracks.Select(t => Dispatch.BowlForTrack(world.Network, t.Track))
                    .Where(x => x != null && x.Tracks.Count(t => t.Length >= 140) >= 3).OrderBy(x => x.Tracks.Count).FirstOrDefault();
                if (b == null)
                    continue;
                bowl = b;
                free = b.Tracks.Where(t => t.Length >= 140).OrderByDescending(t => t.Length).ToList();
                station = st;
                break;
            }
            if (bowl == null)
            {
                Fail(name, "no yard near with three tracks long enough");
                yield break;
            }
            // Going to a yard fills it with the game's own cars: cleared away here, in the clone's own world.
            var spot = world.Network.WorldPointAt(new TrackPosition(free[0].Track, free[0].Length / 2));
            PlayerManager.TeleportPlayer(spot + Vector3.right * 8 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(25);
            world.ScanCars();
            var owners = new HashSet<int>();
            var there = new List<OccupiedSpan>();
            foreach (var t in bowl.Tracks)
            {
                world.Occupancy.Standing(t.Track, near.Read().Owner, there);
                foreach (var x in there)
                    owners.Add(x.Owner);
            }
            yield return ClearSpawned(Trainset.allSets.Where(x => x != null && owners.Contains(x.id)).SelectMany(x => x.cars).ToList());
            var mixed = free[0];
            var rail = world.Network.Tracks[mixed.Track];
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var cut = SpawnTestTrain(new List<TrainCarLivery> { flat, flat, flat, flat }, rail, mixed.Length / 2 - 35, false);
            var engine = SpawnTestTrain(new List<TrainCarLivery> { Livery("LocoDE2") }, world.Network.Tracks[free[1].Track], free[1].Length / 2, false);
            var spawned = (cut ?? new List<TrainCar>()).Concat(engine ?? new List<TrainCar>()).ToList();
            if (cut?.Count != 4 || engine?.Count != 1)
            {
                Fail(name, $"couldn't spawn the cars at {bowl.Name}");
                yield return ClearSpawned(spawned);
                yield break;
            }
            yield return new WaitForSeconds(2);
            CoupleEveryCar(cut);
            yield return new WaitForSeconds(3);
            foreach (var c in cut)
                c.brakeSystem.SetHandbrakePosition(1f);
            DV.Simulation.Controllers.StartupHelper.Startup(engine[0]);
            yield return new WaitForSeconds(10);
            world.ScanCars();
            Remember(spawned);
            var one = new List<TrainCar> { cut[0], cut[2] };
            var two = new List<TrainCar> { cut[1], cut[3] };
            var jobs = new[] { MakeHaul(world, station, one, mixed, free[1]), MakeHaul(world, station, two, mixed, free[2]) };
            var s = Host.SessionFor(engine[0], true);
            Main.LastNotified = null;
            Line($"{name}: at {bowl.Name}, {free.Count} of {bowl.Tracks.Count} tracks long enough; {jobs[0].ID} and {jobs[1].ID} mixed on {mixed.Id}");
            var run = SortRun.Start(s, world, bowl, SortMode.ByJob, false, out var problems);
            if (run == null)
                Fail(name, "the sort didn't start: " + string.Join("; ", problems));
            var wait = 0;
            while (run != null && wait < 120 && s.Sort == run && s.Engineer.Route == null)
            {
                yield return new WaitForSeconds(0.5f);
                wait++;
            }
            var route = s.Engineer.Route;
            var last = route?.Legs[route.Legs.Count - 1];
            var into = last != null ? last.Pieces[last.Pieces.Count - 1] : default;
            List<TrainCar> blocker = null;
            if (route != null && into.Track == mixed.Track)
            {
                var spans = new List<OccupiedSpan>();
                world.Occupancy.Standing(mixed.Track, int.MinValue, spans);
                var forward = into.Direction == TrackDirection.Forward;
                var gap = byLoco ? 24 : 32;
                var start = forward ? spans.Min(x => x.From) - gap : spans.Max(x => x.To) + (byLoco ? 10 : 15);
                blocker = SpawnTestTrain(new List<TrainCarLivery> { byLoco ? Livery("LocoDE2") : flat }, rail, start, false);
            }
            if (run != null && (blocker == null || blocker.Count != 1))
                Fail(name, $"nothing could be put in its way: route {route != null}, onto {(into.Track == mixed.Track ? mixed.Id : "another track")}, status '{s.Engineer.Status}'");
            else if (run != null)
            {
                blocker[0].brakeSystem.SetHandbrakePosition(1f);
                spawned.AddRange(blocker);
                Remember(blocker);
                var replans = typeof(SortRun).GetField("heldReplans", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var loco = engine[0];
                var statuses = new List<string>();
                var elapsed = 0f;
                var most = 0;
                var hit = false;
                var speed = 0f;
                var movedOnAt = -1f;
                while (elapsed < 1200 && s.Sort == run && !hit)
                {
                    yield return new WaitForSeconds(0.5f);
                    elapsed += 0.5f;
                    var st = s.Engineer.Status ?? "";
                    if (statuses.Count == 0 || !statuses[statuses.Count - 1].EndsWith(st, StringComparison.Ordinal))
                        statuses.Add($"t={elapsed:F0} {st}");
                    most = Math.Max(most, (int)replans.GetValue(run));
                    if (movedOnAt < 0 && loco.trainset.cars.Count > 1)
                        movedOnAt = elapsed;
                    var now = Mathf.Abs(loco.GetForwardSpeed());
                    hit = loco.derailed || spawned.Any(c => c != null && c.derailed) || speed - now > 2.5f;
                    speed = now;
                    if ((int)(elapsed * 2) % 60 == 0)
                        Trace(s, name, elapsed);
                }
                Line($"{name}: {string.Join(" | ", statuses.Take(60))}");
                bool Together(List<TrainCar> cars) => cars[0].trainset == cars[1].trainset && cars[0].logicCar.CurrentTrack == cars[1].logicCar.CurrentTrack
                    && Mathf.Abs(cars[0].trainset.cars.IndexOf(cars[0]) - cars[1].trainset.cars.IndexOf(cars[1])) == 1;
                var sorted = Together(one) && Together(two);
                var ended = s.Sort != run;
                Check(name, !hit && ended && !string.IsNullOrEmpty(Main.LastNotified) && (byLoco || sorted),
                    $"ended {ended} after {elapsed:F0} s; planned again {most} times; first cars taken at {movedOnAt:F0} s; each job's cars together {sorted}; hit or derailed {hit}; told '{Main.LastNotified}'; '{run.Status}'");
            }
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            foreach (var job in jobs)
                if (job.State == JobState.InProgress)
                    SingletonBehaviour<JobsManager>.Instance.AbandonJob(job);
            yield return ClearSpawned(spawned.Select(Live));
        }
    }
}
#endif
