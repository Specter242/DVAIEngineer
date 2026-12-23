using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using AIEngineer.Game;
using AIEngineer.UI.Tablet;
using DV.Logic.Job;
using DV.Simulation.Controllers;
using DV.ThingTypes;
using DV.ThingTypes.TransitionHelpers;
using HarmonyLib;
using LocoSim.Implementations;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    /// <summary>
    /// Run only when named, each in a fresh game (they move the player about
    /// the map). "motors": heavy trains climbing with the throttle eased as the
    /// traction motors heat, and a fuse lost on the run. "grip": a DE2 and 300 t
    /// on dry and wet rail, the published throttle against the present one. "firing": a steam loco
    /// the player fires, on whatever firing the clone has (stock, or Realistic
    /// Firing with --with RealisticFiring): the engineer leaves the fire alone,
    /// warns, and waits for steam and water in every kind of order.
    /// "gradestart": heavy trains started uphill. "cssetout": a set-out from
    /// City South's A3L onto C1O with cars on it, as a job.
    /// "firebutton": the Engineers card's Fire button, through the Comms
    /// Tablet's app entries (merged, with --with CommsTablet).
    /// </summary>
    internal static partial class SelfTest
    {
        private sealed class Slope
        {
            public int Track;
            public double Length, Grade;
            public bool Rising;
            public string Name;
            public Vector3 Middle;
        }

        private static List<Slope> Slopes(World world, Func<float[], double, bool> wanted)
        {
            var found = new List<Slope>();
            for (var t = 0; t < world.Network.Tracks.Length; t++)
            {
                var track = world.Network.Tracks[t];
                var set = track.GetKinkedPointSet();
                if (set == null || set.points == null || set.points.Length < 8 || world.Occupancy.IsOccupied(t, int.MinValue))
                    continue;
                var heights = set.points.Select(p => (float)p.position.y).ToArray();
                if (!wanted(heights, set.span))
                    continue;
                var middle = set.points[set.points.Length / 2].position;
                found.Add(new Slope
                {
                    Track = t,
                    Length = set.span,
                    Grade = Math.Abs(heights[heights.Length - 1] - heights[0]) / set.span,
                    Rising = heights[heights.Length - 1] > heights[0],
                    Name = track.name,
                    Middle = new Vector3((float)middle.x, (float)middle.y, (float)middle.z),
                });
            }
            return found;
        }

        private static List<Slope> Climbs(World world) => Slopes(world, (h, span) =>
        {
            var n = h.Length - 1;
            int a = 0, b = n / 4, c = n / 2, d = 3 * n / 4;
            return span >= 340 && ((h[a] < h[b] && h[b] < h[c] && h[c] < h[d] && h[d] < h[n]) || (h[a] > h[b] && h[b] > h[c] && h[c] > h[d] && h[d] > h[n]));
        }).OrderByDescending(s => s.Grade).ToList();

        private static List<Slope> LevelTracks(World world) => Slopes(world, (h, span) => span >= 600 && h.Max() - h.Min() <= 0.002 * span)
            .OrderByDescending(s => s.Length).ToList();

        private static void CoupleEveryCar(List<TrainCar> cars)
        {
            foreach (var c in cars)
            {
                if (c.frontCoupler != null && c.frontCoupler.coupledTo == null)
                    c.frontCoupler.TryCouple(false, false, 5f);
                if (c.rearCoupler != null && c.rearCoupler.coupledTo == null)
                    c.rearCoupler.TryCouple(false, false, 5f);
            }
        }

        private static TrainCarLivery Livery(string id) => DV.Globals.G.Types.Liveries.FirstOrDefault(l => l.id == id);

        // What BuildTrain made, for the step after it.
        private static List<TrainCar> builtCars;

        // Strict spawning advances from the track origin by at most 800 points.
        // Seek directly for long tracks so a downhill run begins at the intended end.
        private static List<TrainCar> SpawnTestTrain(List<TrainCarLivery> liveries, RailTrack track, double start, bool flip)
        {
            var points = track.GetKinkedPointSet();
            if (points.GetPointIndexForSpan(start) < 800)
                return CarSpawner.Instance.SpawnCarTypesOnTrackStrict(liveries, track, false, true, start, flip);

            var cursor = new DV.PointSet.PointSetTraveller(points);
            var data = new CarSpawner.CarSpawnData[liveries.Count];
            var at = start;
            for (var i = 0; i < data.Length; i++)
            {
                var index = flip ? i : data.Length - 1 - i;
                var prefab = liveries[index].prefab;
                var bounds = prefab.GetComponent<TrainCar>().Bounds;
                if (at + bounds.size.z > points.span)
                    return null;
                cursor.MoveToSpan(at + bounds.extents.z);
                var position = (Vector3)cursor.worldPosition + WorldMover.currentMove;
                var forward = flip ? -cursor.worldForward : cursor.worldForward;
                if (CarSpawner.IsBoxOverlapping(position, bounds.extents, Quaternion.LookRotation(forward)))
                    return null;
                data[index] = new CarSpawner.CarSpawnData(prefab, bounds, position, forward, false);
                at += bounds.size.z;
            }
            var spawn = new CarSpawner.SpawnData(track, (float)(at - start), 0f, CarSpawner.SpawnDataResult.OK, data, flip);
            return CarSpawner.Instance.SpawnCars(spawn, false, true);
        }

        /// <summary>
        /// A train with its loco leading, front first, uphill on a slope (from
        /// its low end if <paramref name="fromLowEnd"/>), loaded, coupled,
        /// started, and held by the engineer on its brakes.
        /// </summary>
        private static IEnumerator BuildTrain(World world, Slope slope, string[] power, int hoppers, bool fromLowEnd, bool level, int emptyHoppers = 0, bool downhill = false)
        {
            builtCars = null;
            PlayerManager.TeleportPlayer(slope.Middle + Vector3.right * 12 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(10);
            var hopper = TrainCarType.HopperBrown.ToV2();
            var length = power.Length * 20 + (hoppers + emptyHoppers) * 14.0 + 20;
            var start = downhill
                ? (slope.Rising ? slope.Length - length - 30 : 30)
                : (!fromLowEnd ? slope.Length / 2 - length / 2 : slope.Rising ? 30 : slope.Length - length - 30);
            var track = world.Network.Tracks[slope.Track];
            foreach (var reversed in new[] { false, true })
            {
                foreach (var flip in new[] { false, true })
                {
                    var list = power.Select(Livery).Concat(Enumerable.Repeat(hopper, hoppers + emptyHoppers)).ToList();
                    if (reversed)
                        list.Reverse();
                    var cars = SpawnTestTrain(list, track, start, flip);
                    if (cars == null || cars.Count < list.Count)
                    {
                        if (cars != null)
                            yield return ClearSpawned(cars);
                        continue;
                    }
                    yield return new WaitForSeconds(1);
                    foreach (var c in cars)
                        c.brakeSystem?.SetHandbrakePosition(1f);
                    var loco = cars.First(c => c.IsLoco);
                    var wagons = cars.Where(c => !c.carLivery.id.StartsWith("Loco", StringComparison.Ordinal)).ToList();
                    var leads = wagons.Count == 0 || Vector3.Dot(loco.transform.forward, loco.transform.position - wagons.Aggregate(Vector3.zero, (v, c) => v + c.transform.position) / wagons.Count) > 0;
                    // On the level from one end, the way with the track ahead of it.
                    var roomAhead = !fromLowEnd || Vector3.Dot(loco.transform.forward, slope.Middle - (loco.transform.position - WorldMover.currentMove)) > 0;
                    var facingOk = level ? roomAhead : (downhill ? loco.transform.forward.y < 0 : loco.transform.forward.y > 0);
                    if (leads && facingOk)
                    {
                        yield return new WaitForSeconds(2);
                        foreach (var c in wagons.Take(hoppers))
                            c.logicCar.LoadCargo(c.logicCar.capacity, CargoType.Coal);
                        CoupleEveryCar(cars);
                        yield return new WaitForSeconds(4);
                        CoupleEveryCar(cars);
                        StartupHelper.Startup(loco);
                        yield return new WaitForSeconds(10);
                        world.ScanCars();
                        builtCars = cars;
                        yield break;
                    }
                    yield return ClearSpawned(cars);
                }
            }
        }

        /// <summary>The engineer holds the train on its brakes, then the hand brakes come off: a train left as a crew leaves one.</summary>
        private static IEnumerator HeldOnItsBrakes(Session s, List<TrainCar> cars, Action<int> onSecond = null)
        {
            s.SetRoad(true, 0);
            var wagons = cars.Where(c => !c.carLivery.id.StartsWith("Loco", StringComparison.Ordinal) && c.brakeSystem != null).ToList();
            for (var wait = 0; wait < 60; wait++)
            {
                yield return new WaitForSeconds(1);
                onSecond?.Invoke(wait + 1);
                if (wait > 20 && (wagons.Count == 0 || wagons.Min(c => c.brakeSystem.brakeCylinderPressure) > 1.8f))
                    break;
            }
            foreach (var c in cars)
                c.brakeSystem?.SetHandbrakePosition(0f);
            yield return new WaitForSeconds(4);
        }

        private static IEnumerator ShutdownPart()
        {
            var world = Host.World;
            world.ScanCars();
            var site = LevelTracks(world).FirstOrDefault(c => c.Length >= 342);
            if (site != null)
                yield return BuildTrain(world, site, new[] { "LocoDE2" }, 0, false, true);
            var cars = site != null ? builtCars : null;
            var loco = cars?.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail("shutdown", "couldn't place the DE2");
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            var old = Main.Settings.AutoShutdown;
            try
            {
                yield return HeldOnItsBrakes(s, cars);
                Main.Settings.AutoShutdown = true;
                var here = s.Read().EndA;
                s.GiveOrder(new Waypoint(here) { Here = true }, false);
                s.GiveOrder(new Waypoint(here) { Here = true, WaitSeconds = 8 }, true);
                yield return new WaitForSeconds(4);
                Check("shutdown waits for the queue", s.Controls.EngineRunning && s.Engineer.Queue.Count == 1, s.Engineer.Status);
                yield return new WaitForSeconds(18);
                Check("shutdown parks a light DE2", s.Engineer.Mode == EngineerMode.Off &&
                    !s.Controls.EngineRunning && loco.brakeSystem.handbrakePosition >= 0.95f,
                    $"{s.Engineer.Mode}, running {s.Controls.EngineRunning}, hand brake {loco.brakeSystem.handbrakePosition:F2}");
            }
            finally
            {
                Main.Settings.AutoShutdown = old;
                s.Stop(secure: true);
            }
            yield return ClearSpawned(cars);
        }

        private static IEnumerator MotorsPart()
        {
            var world = Host.World;
            world.ScanCars();
            var climbs = Climbs(world);
            var level = LevelTracks(world);
            Line("motors: steepest clear tracks: " + string.Join("; ", climbs.Take(8).Select(c => string.Format(CultureInfo.InvariantCulture, "{0} {1:F0} m {2:P2}", c.Name, c.Length, c.Grade))));
            Slope Long(double least, double most, double length) => climbs.Where(c => c.Grade >= least && c.Grade <= most && c.Length >= length).OrderByDescending(c => c.Length).FirstOrDefault();
            var de2 = new[] { "LocoDE2" };
            var de6 = new[] { "LocoDE6" };
            var be2 = new[] { "LocoMicroshunter" };
            yield return Caught("motors: DE2 from a stand", Climb(world, "a DE2 and 3 loaded hoppers start on a grade", climbs.FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.016 && c.Length >= 342), de2, 3, 100, 180, false));
            yield return Caught("motors: DE2 long climb", Climb(world, "a DE2 and 3 loaded hoppers on a long climb", Long(0.014, 0.022, 1500), de2, 3, 1200, 600, true));
            yield return Caught("motors: DE2 steeper climb", Climb(world, "a DE2 and 3 loaded hoppers on a steeper climb", Long(0.018, 0.022, 1500), de2, 3, 1200, 600, true));
            yield return Caught("motors: DE6 long climb", Climb(world, "a DE6 and 13 loaded hoppers on a long climb", Long(0.014, 0.022, 1500), de6, 13, 1000, 600, true));
            yield return Caught("motors: BE2", Climb(world, "a BE2 and a loaded hopper on a grade", Long(0.009, 0.022, 500), be2, 1, 300, 300, true));
            yield return Caught("motors: level", Climb(world, "a DE2 and 6 loaded hoppers on the level", level.FirstOrDefault(c => c.Length >= 1500), de2, 6, 1000, 420, true, true));
            yield return Caught("motors: the fuse", FuseLost(world, level.FirstOrDefault(c => c.Length >= 1000)));
            yield return Caught("motors: dead loco's brake", DeadLocoBrake(world, climbs.FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.016 && c.Length >= 600)));
        }

        /// <summary>The dead loco's brake case on its own (<c>--only deadloco</c>).</summary>
        private static IEnumerator DeadLocoPart()
        {
            var world = Host.World;
            world.ScanCars();
            yield return DeadLocoBrake(world, Climbs(world).FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.016 && c.Length >= 600));
        }

        /// <summary>
        /// A light DE2 held on a grade with its engine off and its air gone (<c>--only coldpark</c>): it has to stand
        /// on its hand brake, and once released, wait for air to stop by before it lets the hand brake off.
        /// </summary>
        private static IEnumerator ColdParkPart()
        {
            yield return Caught("held without its fire", ColdSteamPark());
            yield return ColdDieselPark();
        }

        /// <summary>An S282 the player fires, cold: its hand brake is its tender's, and "Fire: you" counts it fit to run.</summary>
        private static IEnumerator ColdSteamPark()
        {
            const string name = "held without its fire: stands on its hand brake";
            var world = Host.World;
            world.ScanCars();
            var slope = Climbs(world).FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.022 && c.Length >= 342);
            if (slope != null)
                yield return BuildTrain(world, slope, new[] { "LocoS282A", "LocoS282B" }, 0, false, false);
            var cars = slope != null ? builtCars : null;
            var loco = cars?.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "couldn't place the loco");
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            s.Steam.PlayerFires = true;
            loco.brakeSystem.SetMainReservoirPressure(9f);
            yield return HeldOnItsBrakes(s, cars);
            var refused = s.Pause();
            yield return new WaitForSeconds(3);
            // It comes with its fire lit. Out, and with its air still up, the hand brake has to go on.
            var firebox = loco.SimController.SimulationFlow.OrderedSimComps.OfType<Firebox>().First();
            for (var w = 0; w < 10 && s.Controls.EngineRunning; w++)
            {
                firebox.extinguishExtIn.ExternalValueUpdate(1f);
                yield return new WaitForSeconds(1);
            }
            yield return new WaitForSeconds(3);
            var wheel = loco.SimController.controlsOverrider.Handbrake;
            var air = loco.brakeSystem.mainReservoirPressure - 1f;
            var onForFire = !s.Controls.EngineRunning && air >= 5f && wheel != null && wheel.Value >= 0.95f;
            var stood = loco.transform.position - WorldMover.currentMove;
            var cylinder = 0f;
            for (var w = 0; w < 45; w++)
            {
                foreach (var c in cars)
                {
                    c.brakeSystem.SetMainReservoirPressure(0f);
                    c.brakeSystem.SetAuxReservoirPressure(1f);
                    c.brakeSystem.ClearCylinderPressure();
                }
                yield return new WaitForSeconds(1);
                if (w >= 5)
                    cylinder = Mathf.Max(cylinder, cars.Max(c => c.brakeSystem.brakeCylinderPressure) - 1f);
            }
            var moved = Vector3.Distance(loco.transform.position - WorldMover.currentMove, stood);
            Check(name, refused == null && onForFire && s.Paused && !s.Controls.EngineRunning && wheel != null && wheel.Value >= 0.95f && cylinder < 0.1f && moved < 0.5f,
                string.Format(CultureInfo.InvariantCulture, "{0} {1:P2}: moved {2:F2} m in 45 s without air; hand brake {3:F2}, cylinder {4:F2} bar at most, fire out {5}, held {6} {7}; on as the fire went out {8}, air then {9:F1} bar",
                    slope.Name, slope.Grade, moved, wheel?.Value ?? -1f, cylinder, !s.Controls.EngineRunning, s.Paused, refused, onForFire, air));
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator ColdDieselPark()
        {
            const string name = "held without its engine: ";
            var world = Host.World;
            world.ScanCars();
            var slope = Climbs(world).FirstOrDefault(c => c.Grade >= 0.009 && c.Grade <= 0.022 && c.Length >= 342);
            if (slope == null)
            {
                Fail(name + "set up", "no such track clear");
                yield break;
            }
            yield return BuildTrain(world, slope, new[] { "LocoDE2" }, 0, false, false);
            var cars = builtCars;
            var loco = cars?.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name + "set up", $"couldn't place the loco on {slope.Name}");
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1);
            var refused = s.Pause();
            yield return new WaitForSeconds(3);
            var overrider = loco.SimController.controlsOverrider;
            var brakes = loco.brakeSystem;
            overrider.PowerOff?.Set(1f);
            for (var w = 0; w < 25 && s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1);
            var off = !s.Controls.EngineRunning;
            brakes.SetMainReservoirPressure(0f);
            var stood = loco.transform.position - WorldMover.currentMove;
            var cylinder = 0f;
            for (var w = 0; w < 60; w++)
            {
                brakes.SetMainReservoirPressure(0f);
                brakes.ClearCylinderPressure();
                yield return new WaitForSeconds(1);
                if (w >= 5)
                    cylinder = Mathf.Max(cylinder, brakes.brakeCylinderPressure - 1f);
            }
            var moved = Vector3.Distance(loco.transform.position - WorldMover.currentMove, stood);
            Check(name + "stands on its hand brake", refused == null && off && s.Paused && !s.Controls.EngineRunning && brakes.handbrakePosition >= 0.95f && cylinder < 0.1f && moved < 0.5f,
                string.Format(CultureInfo.InvariantCulture, "{0} {1:P2}: moved {2:F2} m in 60 s without air; hand brake {3:F2}, cylinder {4:F2} bar at most, engine off {5}, held {6} {7}",
                    slope.Name, slope.Grade, moved, brakes.handbrakePosition, cylinder, off, s.Paused, refused));

            // The engine started again by hand while it is still held, its reservoir near empty.
            foreach (var fuse in loco.SimController.SimulationFlow.AllFuses)
                fuse.ChangeState(true);
            overrider.Starter?.Set(1f);
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1);
            overrider.Starter?.Set(0f);
            brakes.SetMainReservoirPressure(1f);
            yield return new WaitForSeconds(2);
            var stillOn = s.Controls.EngineRunning && brakes.handbrakePosition >= 0.95f;
            stood = loco.transform.position - WorldMover.currentMove;
            brakes.SetMainReservoirPressure(1f);
            s.Resume();
            s.SetRoad(true, 20 / 3.6);
            var waitedForAir = false;
            var releasedAt = -1f;
            var back = 0f;
            float run = 0, elapsed = 0;
            while (elapsed < 180 && run < 20)
            {
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
                waitedForAir |= s.Engineer.Status == "Building air before letting the hand brake off" && brakes.handbrakePosition >= 0.95f;
                if (releasedAt < 0 && brakes.handbrakePosition < 0.95f)
                    releasedAt = brakes.mainReservoirPressure;
                run += Math.Max(0, loco.GetForwardSpeed()) * 0.5f;
                back += Math.Max(0, -loco.GetForwardSpeed()) * 0.5f;
            }
            Check(name + "builds air, then goes", stillOn && waitedForAir && releasedAt >= 5.8f && back < 1f && run >= 20,
                string.Format(CultureInfo.InvariantCulture, "hand brake kept while held {0}; waited for air {1}; let off at {2:F1} bar on the gauge; {3:F1} m on and {4:F2} m back in {5:F0} s; status '{6}'",
                    stillOn, waitedForAir, releasedAt - 1f, run, back, elapsed, s.Engineer.Status));
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        /// <summary>
        /// #249: a DE2 hauling a dead DE2 (coupled on air, not MU'd) whose
        /// independent brake was left full on, and 3 loaded hoppers, up a grade.
        /// The dead loco's reservoir charges from the train line, so its brake
        /// really holds; the engineer has to take it off and climb.
        /// </summary>
        private static IEnumerator DeadLocoBrake(World world, Slope slope)
        {
            const string name = "motors: a DE2 hauls a dead DE2 left with its independent brake on";
            const double meters = 300;
            if (slope == null)
            {
                Fail(name, "no such track clear");
                yield break;
            }
            yield return BuildTrain(world, slope, new[] { "LocoDE2", "LocoDE2" }, 3, false, false);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't place the train on {slope.Name}");
                yield break;
            }
            var loco = cars.First(c => c.IsLoco);
            var dead = cars.FirstOrDefault(c => c.IsLoco && c != loco);
            var lever = dead?.SimController?.controlsOverrider?.IndependentBrake;
            // The game plugs the MU cables in as the two couple: unplug the dead one's, as a crew hauling it would.
            if (dead?.muModule != null)
            {
                if (dead.muModule.FrontCable != null && dead.muModule.FrontCable.IsConnected)
                    dead.muModule.FrontCable.Disconnect();
                if (dead.muModule.RearCable != null && dead.muModule.RearCable.IsConnected)
                    dead.muModule.RearCable.Disconnect();
                yield return new WaitForSeconds(1);
            }
            if (lever == null || Session.AreMuLinked(loco, dead))
            {
                Fail(name, lever == null ? "the dead DE2 has no independent brake lever" : "the two DE2s came up MU-linked");
                yield return ClearSpawned(cars);
                yield break;
            }
            lever.Set(1f);
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1f);
            var heldAt = dead.brakeSystem.brakeCylinderPressure - 1f;
            s.SetRoad(true, 30 / 3.6);
            double run = 0;
            float elapsed = 0;
            while (elapsed < 300 && run < meters && !cars.Any(c => c == null || c.derailed))
            {
                yield return new WaitForSeconds(1);
                elapsed += 1;
                run += Math.Max(0, loco.GetForwardSpeed());
                if ((int)elapsed % 15 == 0)
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F0} run={2:F0} m throttle={3:F2} dead loco lever={4:F2} cylinder={5:F2} bar | {6}",
                        name, elapsed, run, s.Controls.Throttle, lever.Value, dead.brakeSystem.brakeCylinderPressure - 1f, s.Engineer.Status));
            }
            var detail = string.Format(CultureInfo.InvariantCulture, "{0} {1:P2}: {2:F0} m in {3:F0} s; dead loco's cylinder {4:F2} bar held, {5:F2} bar at the end, lever {6:F2}; status '{7}'",
                slope.Name, slope.Grade, run, elapsed, heldAt, dead.brakeSystem.brakeCylinderPressure - 1f, lever.Value, s.Engineer.Status);
            (run >= meters && lever.Value <= 0.05f ? (Action<string, string>)Pass : Fail)(name, detail);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator Climb(World world, string name, Slope slope, string[] power, int hoppers, double meters, float seconds, bool fromLowEnd, bool isLevel = false)
        {
            name = "motors: " + name;
            if (slope == null || power.Any(p => Livery(p) == null))
            {
                Fail(name, slope == null ? "no such track clear" : "no such loco");
                yield break;
            }
            yield return BuildTrain(world, slope, power, hoppers, fromLowEnd, isLevel);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't place the train on {slope.Name}");
                yield break;
            }
            var loco = cars.First(c => c.IsLoco);
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            // Allow cold diesel auto-start (Dynamic Seasons winter requires 5-12 s continuous cranking).
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1f);
            s.SetRoad(true, 40 / 3.6);
            var sandBefore = Session.SandSecondsForTest;
            var slipper = loco.SimController?.wheelslipController;
            double run = 0;
            float elapsed = 0, hottest = 0, eased = 0, slowest = float.MaxValue;
            var fuse = false;
            while (elapsed < seconds && run < meters)
            {
                yield return new WaitForSeconds(1);
                elapsed += 1;
                var v = loco.GetForwardSpeed();
                run += Math.Max(0, v);
                var heat = s.Motors != null ? s.Motors.Temperature : 0f;
                hottest = Mathf.Max(hottest, heat);
                if (heat > 100)
                    eased += 1;
                if (run > 30)
                    slowest = Mathf.Min(slowest, Mathf.Abs(v));
                fuse |= s.Motors != null && s.Motors.FuseOff;
                if (cars.Any(c => c == null || c.derailed))
                    break;
                if ((int)elapsed % 15 == 0)
                {
                    var grip = slipper != null && slipper.TotalForceLimit > 1f && slipper.DrivingForce != null
                        ? Math.Abs(slipper.DrivingForce.generatedForce) / slipper.TotalForceLimit
                        : 0f;
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F0} run={2:F0} m v={3:F1} km/h throttle={4:F2} motors={5:F1} C amps={6:P0} grip={7:P0} sand={8} | {9}",
                        name, elapsed, run, v * 3.6f, s.Controls.Throttle, heat, s.Motors?.AmpsShare ?? 0f, grip, s.Controls.Sanding, s.Engineer.Status));
                }
            }
            var sandUsed = Session.SandSecondsForTest - sandBefore;
            var derailed = cars.Any(c => c == null || c.derailed);
            var detail = string.Format(CultureInfo.InvariantCulture, "{0} {1:P2}: {2:F0} m in {3:F0} s; hottest {4:F1} C, {5:F0} s over 100 C; slowest once moving {6:F1} km/h; sand {10:F1} s; fuse off {7}; derailed {8}; status '{9}'",
                slope.Name, slope.Grade, run, elapsed, hottest, eased, slowest * 3.6f, fuse, derailed, s.Engineer.Status, sandUsed);
            (run >= meters && !fuse && !derailed && hottest < 120 ? (Action<string, string>)Pass : Fail)(name, detail);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator FuseLost(World world, Slope track)
        {
            const string name = "motors: the fuse lost on the run";
            yield return BuildTrain(world, track, new[] { "LocoDE2" }, 0, false, true);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, "couldn't place the loco");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            foreach (var c in cars)
                c.brakeSystem?.SetHandbrakePosition(0f);
            s.SetRoad(true, 30 / 3.6);
            for (var i = 0; i < 40 && Mathf.Abs(loco.GetForwardSpeed()) < 5; i++)
                yield return new WaitForSeconds(1);
            var set = loco.SimController.simFlow.OrderedSimComps.OfType<TractionMotorSet>().First();
            var reference = (FuseReference)TractionMotors.FuseField.GetValue(set);
            loco.SimController.simFlow.TryGetFuse(reference.fuseId, out var fuse);
            var speedBefore = Mathf.Abs(loco.GetForwardSpeed());
            fuse.ChangeState(false);
            float waited = 0;
            while (waited < 60 && Mathf.Abs(loco.GetForwardSpeed()) > 0.05f)
            {
                yield return new WaitForSeconds(1);
                waited += 1;
            }
            yield return new WaitForSeconds(5);
            var status = s.Engineer.Status;
            var throttle = s.Controls.Throttle;
            var note = s.LastNote ?? "";
            var held = status == TractionMotors.FuseStatus && throttle < 0.01f && Mathf.Abs(loco.GetForwardSpeed()) < 0.05f && note.Contains("fuse");
            (held ? (Action<string, string>)Pass : Fail)(name, $"from {speedBefore * 3.6f:F0} km/h, stopped in {waited:F0} s; throttle {throttle:F2}; status '{status}'; told '{note}'");
            fuse.ChangeState(true);
            var start = loco.transform.position;
            waited = 0;
            while (waited < 40 && Vector3.Distance(loco.transform.position, start) < 5)
            {
                yield return new WaitForSeconds(1);
                waited += 1;
            }
            (Vector3.Distance(loco.transform.position, start) >= 5 ? (Action<string, string>)Pass : Fail)("motors: it goes on once the fuse is back", $"{Vector3.Distance(loco.transform.position, start):F1} m in {waited:F0} s; status '{s.Engineer.Status}'");
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        // ---- Grip ----

        private static void SetWetness(float wetness)
        {
            var driverType = Type.GetType("DV.WeatherSystem.WeatherDriver, DV.WeatherSystem", true);
            var driver = driverType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy).GetValue(null);
            var value = driverType.GetProperty("WetnessValue").GetValue(driver);
            value.GetType().GetMethod("EngageOverride").Invoke(value, new object[] { wetness });
        }

        /// <summary>
        /// A DE2 and about 300 t started on dry and wet rail, on the grade
        /// nearest north of Steel Mill and on a steeper one: the throttle as
        /// 0.15.3 published it, and as it is now. Slip, sand, and wheel wear
        /// are logged for each.
        /// </summary>
        private static IEnumerator GripPart()
        {
            var world = Host.World;
            world.ScanCars();
            var yard = Dispatch.Yards(world.Network, Vector2.zero).FirstOrDefault(y => y.Id == "SM");
            var sm = yard.Tracks.Select(t => world.Network.MapPointAt(new TrackPosition(t.Track, t.Length / 2))).ToList();
            var at = new Vector2(sm.Average(p => p.x), sm.Average(p => p.y));
            Vector2 Mid(Slope c) => world.Network.MapPointAt(new TrackPosition(c.Track, c.Length / 2));
            double Off(Slope c) => Vector2.Distance(Mid(c), at);
            var climbs = Climbs(world);
            var near = climbs.Where(c => c.Grade >= 0.003 && c.Grade <= 0.012 && c.Length >= 420 && Mid(c).y > at.y).OrderBy(Off).ToList();
            Line("grip: Steel Mill at " + at + "; grades north of it: " + string.Join("; ", near.Take(6).Select(c => string.Format(CultureInfo.InvariantCulture, "{0} {1:F0} m {2:P2}, {3:F0} m off", c.Name, c.Length, c.Grade, Off(c)))));
            var steep = climbs.FirstOrDefault(c => c.Grade >= 0.012 && c.Grade <= 0.016 && c.Length >= 420);
            foreach (var slope in new[] { near.FirstOrDefault(), steep })
            {
                if (slope == null)
                {
                    Fail("grip", "a grade wasn't found");
                    continue;
                }
                foreach (var wet in new[] { 0f, 1f })
                {
                    foreach (var published in new[] { true, false })
                        yield return Caught("grip", GripTrial(world, slope, wet, published));
                }
            }
            SetWetness(0f);
        }

        private static IEnumerator GripTrial(World world, Slope slope, float wet, bool published)
        {
            SetWetness(wet);
            yield return BuildTrain(world, slope, new[] { "LocoDE2" }, 3, true, false, 1);
            var cars = builtCars;
            var label = string.Format(CultureInfo.InvariantCulture, "{0}, {1} rail, {2} {3:P2}", published ? "as published" : "now", wet > 0 ? "wet" : "dry", slope.Name, slope.Grade);
            if (cars == null)
            {
                Fail("grip", $"{label}: couldn't place the train");
                yield break;
            }
            var loco = cars.First(c => c.IsLoco);
            var s = Host.SessionFor(loco, true);
            var t = s.Engineer.Tuning;
            if (published)
            {
                t.ThrottleRate = 0.12;
                t.MotorEaseFrom = double.PositiveInfinity;
                t.SlipRecovery = double.PositiveInfinity;
                t.SandFor = t.SandMost = 10;
            }
            yield return HeldOnItsBrakes(s, cars);
            var flow = loco.SimController.simFlow;
            var sander = flow.OrderedSimComps.OfType<Sander>().FirstOrDefault();
            var wheels = loco.GetComponent<DV.Damage.DamageController>()?.wheels;
            var slipper = loco.SimController.wheelslipController;
            var sandStart = sander?.sand.Value ?? 0;
            var wheelsStart = wheels?.CurrentHitPoints ?? 0;
            var limit = slipper.TotalForceLimit / 1000f;
            s.SetRoad(true, 40 / 3.6);
            double run = 0;
            float elapsed = 0, slipping = 0, sanding = 0, hottest = 0, topSlip = 0;
            var bouts = 0;
            var was = false;
            var fuse = false;
            while (elapsed < 200 && run < 300)
            {
                yield return new WaitForSeconds(0.2f);
                elapsed += 0.2f;
                run += Math.Max(0, loco.GetForwardSpeed()) * 0.2;
                var slip = slipper.wheelslip;
                if (slip > 0)
                    slipping += 0.2f;
                if (slip > 0 && !was)
                    bouts++;
                was = slip > 0;
                topSlip = Mathf.Max(topSlip, slip);
                if (sander != null && sander.sandFlowReadOut.Value > 0.05f)
                    sanding += 0.2f;
                hottest = Mathf.Max(hottest, s.Motors.Temperature);
                fuse |= s.Motors.FuseOff;
                if (cars.Any(c => c == null || c.derailed))
                    break;
                if (Mathf.RoundToInt(elapsed * 5) % 75 == 0)
                    Line(string.Format(CultureInfo.InvariantCulture, "  grip {0}: t={1:F0} run={2:F0} v={3:F1} km/h throttle={4:F2} slip={5:F2} sand={6:F2} motors={7:F0} C limit={8:F0} kN | {9}", label, elapsed, run, loco.GetForwardSpeed() * 3.6f, s.Controls.Throttle, slip, sander?.sandFlowReadOut.Value ?? 0, s.Motors.Temperature, slipper.TotalForceLimit / 1000f, s.Engineer.Status));
            }
            var mass = cars.Sum(c => c.massController.TotalMass) / 1000f;
            Line(string.Format(CultureInfo.InvariantCulture, "grip: RESULT {0}: {1:F0} t; {2:F0} m in {3:F0} s{4}; slipping {5:F1} s in {6} bouts (worst {7:F2}); sand ran {8:F1} s, used {9:F2} of {16:F0}; wheels lost {10:F3} of {11:F0} hit points; hottest {12:F0} C; fuse off {13}; force limit at the start {14:F0} kN; status '{15}'",
                label, mass, run, elapsed, run >= 300 ? "" : " (NOT THERE)", slipping, bouts, topSlip, sanding, sandStart - (sander?.sand.Value ?? 0), wheelsStart - (wheels?.CurrentHitPoints ?? 0), wheels?.fullHitPoints ?? 0, hottest, fuse, limit, s.Engineer.Status, sandStart));
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        // ---- Grade starts ----

        /// <summary>
        /// Heavy trains started uphill from a stand, held on their brakes: a
        /// DE2 and 302 t on wet rail on the grade nearest north of Steel Mill
        /// (it rolled back before power, 2026-11-18) and on 1.56 %; a DE6 and
        /// 9 loaded hoppers and an S282 and 5 on the steepest grade, dry.
        /// </summary>
        private static IEnumerator GradeStartPart()
        {
            var world = Host.World;
            world.ScanCars();
            var climbs = Climbs(world);
            var yard = Dispatch.Yards(world.Network, Vector2.zero).FirstOrDefault(y => y.Id == "SM");
            var sm = yard.Tracks.Select(t => world.Network.MapPointAt(new TrackPosition(t.Track, t.Length / 2))).ToList();
            var at = new Vector2(sm.Average(p => p.x), sm.Average(p => p.y));
            Vector2 Mid(Slope c) => world.Network.MapPointAt(new TrackPosition(c.Track, c.Length / 2));
            var north = climbs.Where(c => c.Grade >= 0.003 && c.Grade <= 0.012 && c.Length >= 420 && Mid(c).y > at.y).OrderBy(c => Vector2.Distance(Mid(c), at)).FirstOrDefault();
            if (only.Contains("gradestart") || only.Contains("wetstart"))
            {
                // About 1 % under the train, as the player described: the tracks near it, each until one stands so.
                var aboutOne = climbs.Where(c => c.Grade >= 0.008 && c.Grade <= 0.012 && c.Length >= 420).OrderBy(c => Vector2.Distance(Mid(c), at)).Take(5).ToList();
                foreach (var c in aboutOne)
                {
                    gradeOk = false;
                    yield return Caught("grade start", GradeStart(world, c, 1f, new[] { "LocoDE2" }, 3, 1, 300, middleFirst: true, within: (0.007, 0.013)));
                    if (gradeOk)
                        break;
                }
                var moderate = climbs.FirstOrDefault(c => c.Grade >= 0.012 && c.Grade <= 0.016 && c.Length >= 420);
                // Road 35, north of Steel Mill: "0.98 %" on average, about 1.6 % where a train stands on it.
                yield return Caught("grade start", GradeStart(world, north, 1f, new[] { "LocoDE2" }, 3, 1, 300, middleFirst: true));
                yield return Caught("grade start", GradeStart(world, moderate, 1f, new[] { "LocoDE2" }, 3, 1, 300));
                if (!only.Contains("drystart") && !only.Contains("gradestart"))
                {
                    SetWetness(0f);
                    yield break;
                }
            }
            var long185 = climbs.Where(c => c.Grade >= 0.017 && c.Grade <= 0.02 && c.Length >= 600).OrderByDescending(c => c.Length).FirstOrDefault();
            yield return Caught("grade start", GradeStart(world, long185, 0f, new[] { "LocoDE6" }, 9, 0, 300));
            yield return Caught("grade start", GradeStart(world, long185, 0f, new[] { "LocoS282A", "LocoS282B" }, 5, 0, 300));
            SetWetness(0f);
        }

        /// <summary>
        /// #251: steam starts on wet rail up a grade, logged closely enough to see
        /// the steam chest fill against the brakes and what the wheels do at
        /// breakaway: chest and feed pressure, regulator, cutoff, grip and slip.
        /// </summary>
        private static IEnumerator SteamStartPart()
        {
            var world = Host.World;
            world.ScanCars();
            var climbs = Climbs(world);
            var moderate = climbs.FirstOrDefault(c => c.Grade >= 0.012 && c.Grade <= 0.016 && c.Length >= 600);
            var steep = climbs.Where(c => c.Grade >= 0.017 && c.Grade <= 0.02 && c.Length >= 600).OrderByDescending(c => c.Length).FirstOrDefault();
            var gentle = climbs.FirstOrDefault(c => c.Grade >= 0.008 && c.Grade <= 0.012 && c.Length >= 420);
            yield return Caught("steam start", SteamStart(world, moderate, new[] { "LocoS282A", "LocoS282B" }, 8));
            yield return Caught("steam start", SteamStart(world, steep, new[] { "LocoS282A", "LocoS282B" }, 5));
            yield return Caught("steam start", SteamStart(world, gentle, new[] { "LocoS060" }, 3));
            SetWetness(0f);
        }

        private static IEnumerator SteamStart(World world, Slope slope, string[] power, int hoppers)
        {
            const double meters = 300;
            var name = string.Format(CultureInfo.InvariantCulture, "steam start: {0} and {1} loaded hoppers, wet rail, {2} {3:P2}", power[0].Replace("Loco", "").Replace("A", ""), hoppers, slope?.Name, slope?.Grade ?? 0);
            if (slope == null || power.Any(p => Livery(p) == null))
            {
                Fail(name, slope == null ? "no such grade clear" : "no such loco");
                yield break;
            }
            SetWetness(1f);
            yield return BuildTrain(world, slope, power, hoppers, true, false);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't place the train on {slope.Name}");
                yield break;
            }
            var loco = cars.First(c => c.IsLoco);
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            var steam = s.Steam;
            if (steam == null)
            {
                Fail(name, "no steam crew for the loco");
                s.Stop(secure: true);
                yield return ClearSpawned(cars);
                yield break;
            }
            var held = s.Read();
            var uphill = s.FrontEnd == ConsistEnd.A ? held.RiseTowardA : -held.RiseTowardA;
            name += string.Format(CultureInfo.InvariantCulture, " (under the train {0:P2})", uphill);
            Line(string.Format(CultureInfo.InvariantCulture, "  {0}: {1:F0} t, holding it takes {2:F1} kN; the rail holds {3:F1} kN unsanded; chest {4:F2} feed {5:F2} bar",
                name, held.TrainMass / 1000, held.TrainMass * 9.81 * (Math.Max(0, uphill) + 0.002) / 1000, held.GripForce / 1000, held.SteamChest, held.SteamFeed));
            var start = loco.transform.position;
            var ahead = loco.transform.forward;
            var slipper = loco.SimController.wheelslipController;
            s.SetRoad(true, 30 / 3.6);
            double run = 0, least = 0;
            float elapsed = 0, slipping = 0, firstOpen = -1, breakaway = -1, chestAtBreakaway = float.NaN, regulatorAtBreakaway = 0, cutoffAtBreakaway = float.NaN;
            float topChestStanding = 0, topGrip = 0;
            var onsets = 0;
            var wasSlipping = false;
            while (elapsed < 600 && run < meters && !cars.Any(c => c == null || c.derailed))
            {
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
                var v = loco.GetForwardSpeed();
                run += Math.Max(0, v) * 0.5;
                least = Math.Min(least, Vector3.Dot(loco.transform.position - start, ahead));
                var regulator = s.Controls.Throttle;
                var chest = steam.ChestPressure;
                var grip = slipper != null && slipper.TotalForceLimit > 1f && slipper.DrivingForce != null ? Math.Abs(slipper.DrivingForce.generatedForce) / slipper.TotalForceLimit : 0f;
                var slip = slipper != null && slipper.IsWheelslipping;
                if (firstOpen < 0 && regulator > 0.02f)
                    firstOpen = elapsed;
                if (breakaway < 0 && v > 0.3f)
                {
                    breakaway = elapsed;
                    chestAtBreakaway = chest;
                    regulatorAtBreakaway = regulator;
                    cutoffAtBreakaway = steam.Cutoff;
                }
                if (breakaway < 0 && !float.IsNaN(chest))
                    topChestStanding = Mathf.Max(topChestStanding, chest);
                topGrip = Mathf.Max(topGrip, grip);
                if (slip)
                    slipping += 0.5f;
                if (slip && !wasSlipping)
                    onsets++;
                wasSlipping = slip;
                var close = firstOpen >= 0 && (Math.Abs(v) < 3f || slip) && elapsed - firstOpen < 120;
                if (close || Mathf.RoundToInt(elapsed * 2) % 10 == 0)
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F1} run={2:F0} m v={3:F2} km/h regulator={4:F2} cutoff={5:F2} chest={6:F2} feed={7:F2} boiler={8:F2} grip={9:P0} slip={10} sand={11} | {12}",
                        name, elapsed, run, v * 3.6f, regulator, steam.Cutoff, chest, steam.FeedPressure, steam.Pressure, grip, slip, s.Controls.Sanding, s.Engineer.Status));
            }
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0:F0} m in {1:F0} s; regulator first open at {2:F1} s, breakaway at {3:F1} s with chest {4:F2} bar, regulator {5:F2}, cutoff {6:F2}; chest standing at most {7:F2} bar; most grip {8:P0}; slipping {9:F1} s in {10} slips; rolled back at most {11:F1} m; status '{12}'",
                run, elapsed, firstOpen, breakaway, chestAtBreakaway, regulatorAtBreakaway, cutoffAtBreakaway, topChestStanding, topGrip, slipping, onsets, -least, s.Engineer.Status);
            var gaveUp = (s.Engineer.Status ?? "").StartsWith("Can't", StringComparison.Ordinal) && (s.LastNote ?? "").StartsWith("can't", StringComparison.Ordinal);
            if (gaveUp)
                detail += $"; hand brakes set {s.Read().HandbrakesOn}, gave up, saying '{s.LastNote}'";
            var ranOut = run >= 100 && (s.Engineer.Status ?? "").StartsWith("Stopped", StringComparison.Ordinal);
            Check(name, (run >= meters || ranOut || gaveUp) && least > -1.5 && !cars.Any(c => c == null || c.derailed), detail);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        // Whether the last GradeStart found the train standing within the grade asked for.
        private static bool gradeOk;

        private static IEnumerator GradeStart(World world, Slope slope, float wet, string[] power, int hoppers, int empty, double meters, bool middleFirst = false, (double Least, double Most)? within = null)
        {
            var name = string.Format(CultureInfo.InvariantCulture, "grade start: {0} and {1} hoppers, {2} rail, {3} {4:P2}", power[0].Replace("Loco", "").Replace("A", ""), hoppers + empty, wet > 0 ? "wet" : "dry", slope?.Name, slope?.Grade ?? 0);
            if (slope == null)
            {
                Fail(name, "no such grade clear");
                yield break;
            }
            SetWetness(wet);
            List<TrainCar> cars = null;
            TrainCar loco = null;
            Session s = null;
            double uphill = 0;
            // From the low end, else from the middle: wherever it stands facing uphill.
            foreach (var fromLowEnd in middleFirst ? new[] { false, true } : new[] { true, false })
            {
                yield return BuildTrain(world, slope, power, hoppers, fromLowEnd, false, empty);
                cars = builtCars;
                if (cars == null)
                    continue;
                loco = cars.First(c => c.IsLoco);
                s = Host.SessionFor(loco, true);
                yield return HeldOnItsBrakes(s, cars);
                var held = s.Read();
                uphill = s.FrontEnd == ConsistEnd.A ? held.RiseTowardA : -held.RiseTowardA;
                if (uphill >= 0.004 && (within == null || (uphill >= within.Value.Least && uphill <= within.Value.Most)))
                {
                    gradeOk = true;
                    break;
                }
                Line(string.Format(CultureInfo.InvariantCulture, "{0}: placed {1}, it stands on {2:P2} the way it goes: tried again", name, fromLowEnd ? "at the low end" : "in the middle", uphill));
                s.Stop(secure: true);
                yield return ClearSpawned(cars);
                cars = null;
            }
            if (cars == null)
            {
                if (within != null)
                    Line($"{name}: no spot stood within the grade asked for");
                else
                    Fail(name, "couldn't place the train facing uphill");
                yield break;
            }
            name += string.Format(CultureInfo.InvariantCulture, " (under the train {0:P2})", uphill);
            var start = loco.transform.position;
            var ahead = loco.transform.forward;
            s.SetRoad(true, 40 / 3.6);
            double run = 0, furthest = 0, rollback = 0, hottest = 0;
            float elapsed = 0;
            s.TookUpPowerForTest = false;
            double topAmps = 0;
            var fuseOff = false;
            var slipper = loco.SimController.wheelslipController;
            float slipping = 0;
            while (elapsed < 300 && run < meters)
            {
                yield return new WaitForSeconds(0.5f);
                elapsed += 0.5f;
                // A rollback after gaining height can end well above the
                // starting point. Measure lost ground along the track.
                run += loco.GetForwardSpeed() * 0.5;
                furthest = Math.Max(furthest, run);
                rollback = Math.Max(rollback, furthest - run);
                hottest = Math.Max(hottest, s.Motors?.Temperature ?? 0);
                if (slipper != null && slipper.IsWheelslipping)
                    slipping += 0.5f;
                topAmps = Math.Max(topAmps, s.Motors?.AmpsShare ?? 0);
                fuseOff |= s.Motors != null && s.Motors.FuseOff;
                if (cars.Any(c => c == null || c.derailed))
                    break;
                if (Mathf.RoundToInt(elapsed * 2) % 20 == 0)
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F0} run={2:F0} m along={3:F1} v={4:F1} km/h throttle={5:F2} current={6:P0} grip={8:P0} sand={9} | {7}", name, elapsed, run, Vector3.Dot(loco.transform.position - start, ahead), loco.GetForwardSpeed() * 3.6f, s.Controls.Throttle, s.Motors?.AmpsShare ?? 0, s.Engineer.Status,
                        slipper != null && slipper.TotalForceLimit > 1f && slipper.DrivingForce != null ? Math.Abs(slipper.DrivingForce.generatedForce) / slipper.TotalForceLimit : 0f, s.Controls.Sanding));
            }
            var detail = string.Format(CultureInfo.InvariantCulture, "{0:F0} m in {1:F0} s; rolled back at most {2:F1} m; took up power against the brakes {3}; slipping {4:F1} s; hottest {5:F0} C; most current {6:P0} of the generator's limit; fuse off {7}; status '{8}'",
                run, elapsed, rollback, s.TookUpPowerForTest, slipping, hottest, topAmps, fuseOff, s.Engineer.Status);
            // A Road move stops where the track ends or a switch is set against it: far enough, once well under way.
            var ranOut = run >= 100 && (s.Engineer.Status ?? "").StartsWith("Stopped", StringComparison.Ordinal);
            var gaveUp = wet > 0 && (s.Engineer.Status ?? "").StartsWith("Can't", StringComparison.Ordinal) && (s.LastNote ?? "").StartsWith("can't", StringComparison.Ordinal);
            if (gaveUp)
                detail += $"; hand brakes set {s.Read().HandbrakesOn}, gave up, saying '{s.LastNote}'";
            Check(name, (run >= meters || ranOut || gaveUp) && rollback < 1.5 && s.TookUpPowerForTest && !fuseOff && !cars.Any(c => c == null || c.derailed), detail);
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }

        // ---- A set-out at City South ----

        /// <summary>
        /// A player's report (2026-11-18): from CS A3L, a set-out onto C1O with
        /// cars at the far end of it went out onto the main line to turn
        /// (8.6 to 12.2 km offline) where coupling to those cars and shoving
        /// them in runs a few hundred meters. Both ways round, as a job.
        /// </summary>
        private static IEnumerator CsSetOutPart()
        {
            var world = Host.World;
            var yards = Dispatch.Yards(world.Network, Vector2.zero);
            NamedTrack Named(string id) => yards.SelectMany(y => y.Tracks).FirstOrDefault(t => t.Id == id);
            var lead = Named("CS-A3L");
            var into = Named("CS-C1O");
            var station = StationController.allStations?.Find(c => c != null && c.stationInfo != null && c.stationInfo.YardID == "CS");
            if (lead == null || into == null || station == null)
            {
                Line($"SKIP cs set-out: not the stock map (A3L {lead != null}, C1O {into != null}, station {station != null})");
                yield break;
            }
            // The two that turned on the main line offline: the free stretch at the entry the train
            // faces the wrong way for. Loco toward the dead end, cars at C1O's west (near) end;
            // loco toward C1O, cars at its east (far) end.
            yield return Caught("cs set-out", CsSetOut(world, station, lead, into, locoTowardC1O: false, carsAtFarEnd: false));
            yield return Caught("cs set-out", CsSetOut(world, station, lead, into, locoTowardC1O: true, carsAtFarEnd: true));
        }

        private static IEnumerator CsSetOut(World world, StationController station, NamedTrack lead, NamedTrack into, bool locoTowardC1O, bool carsAtFarEnd)
        {
            var name = $"cs set-out: the loco {(locoTowardC1O ? "toward C1O" : "toward the dead end")}, cars at C1O's {(carsAtFarEnd ? "far" : "near")} end";
            var c1 = world.Network.Tracks[into.Track];
            var a3 = world.Network.Tracks[lead.Track];
            var points = c1.GetKinkedPointSet().points;
            var c1West = (Vector3)points[0].position;
            PlayerManager.TeleportPlayer(c1West + Vector3.right * 10 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(10);
            // A clean start: whatever stands on the two tracks goes.
            world.ScanCars();
            var lt = new[] { c1.LogicTrack(), a3.LogicTrack() };
            var old = CarSpawner.Instance.AllCars.Where(c => c != null && !c.IsLoco && lt.Contains(c.logicCar?.FrontBogieTrack)).ToList();
            if (old.Count > 0)
                CarSpawner.Instance.DeleteTrainCars(old, true);
            yield return new WaitForSeconds(2);
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var span = c1.GetKinkedPointSet().span;
            var standingCars = CarSpawner.Instance.SpawnCarTypesOnTrackStrict(new List<TrainCarLivery> { flat, flat, flat }, c1, true, true, carsAtFarEnd ? span - 3 * 14 - 30 : 25);
            List<TrainCar> train = null;
            TrainCar loco = null;
            foreach (var reversed in new[] { false, true })
            {
                var list = new List<TrainCarLivery> { Livery("LocoDE2"), flat, flat };
                if (reversed)
                    list.Reverse();
                train = CarSpawner.Instance.SpawnCarTypesOnTrackStrict(list, a3, true, false, 60);
                if (train == null)
                    continue;
                yield return new WaitForSeconds(2);
                loco = train.First(c => c.IsLoco);
                var wagons = train.Where(c => !c.IsLoco).ToList();
                var locoNearer = Vector3.Distance(loco.transform.position, c1West) < wagons.Min(c => Vector3.Distance(c.transform.position, c1West));
                if (locoNearer == locoTowardC1O)
                    break;
                yield return ClearSpawned(train);
                train = null;
            }
            if (standingCars == null || train == null)
            {
                Fail(name, $"couldn't place the cars (standing {standingCars != null}, train {train != null})");
                if (standingCars != null)
                    yield return ClearSpawned(standingCars);
                yield break;
            }
            CoupleEveryCar(train);
            StartupHelper.Startup(loco);
            yield return new WaitForSeconds(10);
            world.ScanCars();
            var s = Host.SessionFor(loco, true);
            Job job = null;
            try
            {
                job = MakeHaul(world, station, train.Where(c => !c.IsLoco).ToList(), lead, into);
            }
            catch (Exception e)
            {
                Fail(name, $"couldn't make the job: {e.GetType().Name}: {e.Message}");
            }
            if (job == null)
            {
                yield return ClearSpawned(train.Concat(standingCars));
                yield break;
            }
            var run = JobRun.Start(s, world, new List<JobView> { Jobs.Read(world, job) }, queue: false, Arrival.BackFirst, out var problems);
            if (run == null)
            {
                Fail(name, "the run didn't start: " + string.Join("; ", problems));
                yield return ClearSpawned(train.Concat(standingCars));
                yield break;
            }
            double odometer = 0, longest = 0;
            float elapsed = 0;
            var reversals = 0;
            while (elapsed < 900 && s.Jobs != null)
            {
                yield return new WaitForSeconds(1);
                elapsed += 1;
                odometer += Math.Abs(loco.GetForwardSpeed());
                var route = s.Engineer.Route;
                if (route != null && route.Length > longest)
                {
                    longest = route.Length;
                    reversals = route.Reversals;
                }
                if ((int)elapsed % 20 == 0)
                    Line($"  {name}: t={elapsed:F0} run {odometer:F0} m | {s.Engineer.Status}");
            }
            var done = job.tasks.TrueForAll(t => t.state == TaskState.Done);
            var setOutOnC1O = train.Where(c => !c.IsLoco).All(c => c.logicCar?.FrontBogieTrack == c1.LogicTrack());
            Check(name, done && odometer < 2000, $"job {(done ? "done" : "NOT done")}, the cars on C1O {setOutOnC1O}; ran {odometer:F0} m in {elapsed:F0} s; longest route {longest:F0} m, {reversals} reversals; status '{s.Engineer.Status}'");
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(train.Concat(standingCars));
        }

        // ---- Firing ----

        /// <summary>A steam loco's works, as the test reads and forces them.</summary>
        private sealed class SteamWorks
        {
            private static readonly FieldInfo VesselField = AccessTools.Field(typeof(Boiler), "vessel");
            private static readonly FieldInfo VolumeField = AccessTools.Field(typeof(Boiler), "totalVolume");
            public readonly Boiler Boiler;
            public readonly Firebox Firebox;
            public readonly Port Injector, Blower, Damper;

            public SteamWorks(TrainCar loco)
            {
                var flow = loco.SimController.simFlow;
                Boiler = flow.OrderedSimComps.OfType<Boiler>().First();
                Firebox = flow.OrderedSimComps.OfType<Firebox>().FirstOrDefault();
                foreach (var c in flow.OrderedSimComps.OfType<ExternalControl>())
                {
                    var id = c.id.ToLowerInvariant();
                    if (id.Contains("injector") && Injector == null)
                        Injector = c.controlExtIn;
                    else if (id.Contains("blower") && Blower == null)
                        Blower = c.controlExtIn;
                    else if (id.Contains("damper") && Damper == null)
                        Damper = c.controlExtIn;
                }
            }

            /// <summary>The boiler made to read so; the level is always given, as a pressure forced alone would move it.</summary>
            public void Force(float pressure, float level)
            {
                var volume = (float)VolumeField.GetValue(Boiler);
                VesselField.SetValue(Boiler, WaterPressureVessel.FromSaveData(volume, pressure, level));
            }

            public void SetHands(float injector, float blower, float damper)
            {
                Injector?.ExternalValueUpdate(injector);
                Blower?.ExternalValueUpdate(blower);
                Damper?.ExternalValueUpdate(damper);
            }

            public string Hands => string.Format(CultureInfo.InvariantCulture, "injector {0:F2}, blower {1:F2}, damper {2:F2}", Injector?.Value ?? -1, Blower?.Value ?? -1, Damper?.Value ?? -1);
        }

        // --only oiling: stationary, so the wheels cannot prime the pump for the crew.
        private static IEnumerator OilingPart()
        {
            var world = Host.World;
            world.ScanCars();
            var track = LevelTracks(world).FirstOrDefault();
            if (track == null)
            {
                Fail("oiling", "no clear level track");
                yield break;
            }
            yield return BuildTrain(world, track, new[] { "LocoS060", "LocoS282A", "LocoS282B" }, 0, false, true);
            var cars = builtCars;
            if (cars == null)
            {
                Fail("oiling", "couldn't place the S060, S282 and tender");
                yield break;
            }
            var lead = cars.First(c => c.carLivery.id == "LocoS060");
            var helper = cars.First(c => c.carLivery.id == "LocoS282A");
            StartupHelper.Startup(helper);
            yield return new WaitForSeconds(5);
            foreach (var loco in new[] { lead, helper })
            {
                var name = loco == lead ? "oiling S060 (player firing)" : "oiling S282 helper";
                var s = Host.SessionFor(loco, true);
                var parts = loco.SimController.simFlow.OrderedSimComps;
                var cups = parts.OfType<ManualOilingPoints>().First();
                var pump = parts.OfType<MechanicalLubricator>().First();
                var cylinders = parts.OfType<ReciprocatingSteamEngine>().First().lubricationNormalized;
                void Seed(float cup, float oil)
                {
                    foreach (var point in cups.oilingPoints)
                        point.SetSaveStateData(cups, new JObject { ["oilLevel"] = cup });
                    pump.SetSaveStateData(new JObject { ["oilNormalized"] = oil });
                }
                void Expect(string stage, float cup, float oil, float before, bool consume)
                {
                    var levels = cups.oilingPoints.Select(p => p.oilLevelNormalizedReadOut.Value).ToArray();
                    var used = before - cups.oilStorage.Value;
                    Check($"{name}: {stage}", levels.All(x => Mathf.Abs(x - cup) < 0.02f)
                        && Mathf.Abs(cylinders.Value - oil) < 0.02f && (consume ? used > 0.01f : Mathf.Abs(used) < 0.01f),
                        $"cups {levels.Min():F3}..{levels.Max():F3}, cylinders {cylinders.Value:F3}, reserve {before:F3} to {cups.oilStorage.Value:F3}");
                }

                var auxiliaries = loco.SimController.controlsOverrider;
                auxiliaries.AirPump.Set(0f);
                auxiliaries.Dynamo.Set(0f);
                s.Steam.PlayerFires = loco == lead;
                Seed(0.25f, 0.25f);
                yield return new WaitForSeconds(2);
                var reserve = cups.oilStorage.Value;
                if (loco == lead)
                    s.SetRoad(true, 0);
                else if (s.SetHelper(lead) is string why)
                {
                    Fail(name, why);
                    break;
                }
                // Before another frame can run Auto-Oiler, the crew must leave both jobs to it.
                var external = UnityModManagerNet.UnityModManager.FindMod("DVAutoOiler")?.Active == true;
                if (external)
                {
                    s.Steam.Tick(Time.time, 0, true, 0, double.PositiveInfinity, true);
                    Expect("defers to Auto-Oiler", 0.25f, 0.25f, reserve, false);
                }
                yield return new WaitForSeconds(3);
                Check($"{name}: starts the air pump and dynamo",
                    auxiliaries.AirPump.Value >= 0.5f && auxiliaries.Dynamo.Value >= 0.5f,
                    $"air pump {auxiliaries.AirPump.Value:F2}, dynamo {auxiliaries.Dynamo.Value:F2}");
                Expect("both low", 1, 1, reserve, true);
                reserve = cups.oilStorage.Value;
                Seed(0.9f, 0.9f);
                cups.oilingPoints.Last().SetSaveStateData(cups, new JObject { ["oilLevel"] = 0.25f });
                yield return new WaitForSeconds(3);
                Expect("cups only", 1, 0.9f, reserve, true);
                reserve = cups.oilStorage.Value;
                Seed(0.7f, 0.25f);
                yield return new WaitForSeconds(3);
                Expect("pump only", 0.7f, 1, reserve, true);
                if (loco == lead)
                {
                    var tank = parts.OfType<ResourceContainer>().First(c => c.resourceType == LocoSim.Resources.ResourceContainerType.OIL);
                    Main.LastNotified = null;
                    tank.consumeExtIn.ExternalValueUpdate(tank.amountReadOut.Value);
                    Seed(0.25f, 0.25f);
                    yield return new WaitForSeconds(3);
                    Expect("empty reserve", 0.25f, 0.25f, 0, false);
                    if (!external)
                    {
                        Check($"{name}: warns when oil runs out", Main.LastNotified?.Contains("has no oil supply") == true, Main.LastNotified ?? "no warning");
                        Main.LastNotified = null;
                        yield return new WaitForSeconds(2);
                        Check($"{name}: no repeat warning", Main.LastNotified?.Contains("has no oil supply") != true, Main.LastNotified ?? "quiet");
                    }
                    tank.refillExtIn.ExternalValueUpdate(tank.capacity);
                    yield return new WaitForSeconds(3);
                    Expect("restocked", 1, 1, tank.capacity, true);
                }
                s.Stop(secure: true);
                reserve = cups.oilStorage.Value;
                Seed(0.25f, 0.25f);
                yield return new WaitForSeconds(3);
                Expect("handed back", 0.25f, 0.25f, reserve, false);
            }
            yield return ClearSpawned(cars);
        }

        private static IEnumerator FiringPart()
        {
            var world = Host.World;
            world.ScanCars();
            var api = Type.GetType("RealisticFiring.FiremanApi, RealisticFiring", false);
            var modeOf = api?.GetMethod("ModeOf", new[] { typeof(TrainCar) });
            var setMode = api?.GetMethod("SetMode", new[] { typeof(TrainCar), typeof(string) });
            Line($"firing: {(api != null ? "with Realistic Firing" : "stock steam")}");
            var track = LevelTracks(world).FirstOrDefault(c => c.Length >= 1800);
            if (track == null)
            {
                Fail("firing", "no long level track clear");
                yield break;
            }
            yield return BuildTrain(world, track, new[] { "LocoS282A", "LocoS282B" }, 0, false, true);
            var cars = builtCars;
            if (cars == null)
            {
                Fail("firing", "couldn't place the S282");
                yield break;
            }
            foreach (var c in cars)
                c.brakeSystem?.SetHandbrakePosition(0f);
            var loco = cars.First(c => c.IsLoco);
            var works = new SteamWorks(loco);
            string Mode() => modeOf?.Invoke(null, new object[] { loco }) as string ?? "-";
            setMode?.Invoke(null, new object[] { loco, "Off" });
            var s = Host.SessionFor(loco, true);
            var crew = s.Steam;
            var said = new List<string>();
            void Listen()
            {
                if (s.LastNote != null && (said.Count == 0 || said[said.Count - 1] != s.LastNote))
                    said.Add(s.LastNote);
            }
            Check("firing: a new engineer leaves the firing to the crew by default", !crew.PlayerFires, "");
            crew.PlayerFires = true;
            var goodLevel = works.Boiler.waterLevelReadOut.Value;
            works.Force(13f, goodLevel);
            works.SetHands(0f, 0.3f, 0.4f);
            var hands = works.Hands;
            var coal = works.Firebox != null ? works.Firebox.coalLevelNormalizedReadOut.Value : 0f;
            var lit = works.Firebox != null && works.Firebox.fireOnReadOut.Value > 0.5f;
            s.SetRoad(true, 15 / 3.6);
            for (var i = 0; i < 25; i++)
            {
                yield return new WaitForSeconds(1);
                Listen();
            }
            var coalNow = works.Firebox != null ? works.Firebox.coalLevelNormalizedReadOut.Value : 0f;
            Check("firing: the engineer leaves the fire and the water alone", works.Hands == hands && Mode() is var mode && (api == null || mode == "Off") && coalNow <= coal + 0.005f,
                $"{works.Hands} (was {hands}); fireman {Mode()}; coal {coal:F3} then {coalNow:F3}; ran at {loco.GetForwardSpeed() * 3.6f:F0} km/h; {crew.Describe()}");
            Check("firing: the player is told at takeover", said.Any(n => n.Contains("you're firing")), string.Join(" | ", said));

            // No steam, in each kind of order: it stops and waits, and goes on by itself.
            var points = new[] { track.Length * 0.1, track.Length * 0.9 };
            foreach (var kind in new[] { "road", "yard", "waypoint" })
            {
                works.Force(13f, goodLevel);
                if (kind == "road")
                    s.SetRoad(true, 15 / 3.6);
                else if (kind == "yard")
                    s.SetYard(true, 400);
                else
                {
                    var here = s.Read().EndA.Offset;
                    s.Engineer.GoTo(new Waypoint(new TrackPosition(track.Track, Math.Abs(points[0] - here) > Math.Abs(points[1] - here) ? points[0] : points[1])) { Label = "firing test" });
                }
                for (var i = 0; i < 40 && Mathf.Abs(loco.GetForwardSpeed()) < 1.5f; i++)
                {
                    works.Force(13f, goodLevel);
                    yield return new WaitForSeconds(1);
                    Listen();
                }
                var moving = Mathf.Abs(loco.GetForwardSpeed());
                float stoppedIn = 0;
                while (stoppedIn < 70 && Mathf.Abs(loco.GetForwardSpeed()) > 0.05f)
                {
                    works.Force(0.5f, goodLevel);
                    yield return new WaitForSeconds(1);
                    stoppedIn += 1;
                    Listen();
                }
                for (var i = 0; i < 5; i++)
                {
                    works.Force(0.5f, goodLevel);
                    yield return new WaitForSeconds(1);
                    Listen();
                }
                var status = s.Engineer.Status ?? "";
                var regulator = s.Controls.Throttle;
                Check($"firing: no steam on a {kind} move: it stops and waits", status.StartsWith("Waiting for steam: you're firing", StringComparison.Ordinal) && regulator < 0.01f && Mathf.Abs(loco.GetForwardSpeed()) < 0.05f,
                    $"from {moving * 3.6f:F0} km/h in {stoppedIn:F0} s; regulator {regulator:F2}; status '{status}'");
                works.Force(4f, goodLevel);
                for (var i = 0; i < 4; i++)
                {
                    works.Force(4f, goodLevel);
                    yield return new WaitForSeconds(1);
                }
                var stillWaiting = (s.Engineer.Status ?? "").StartsWith("Waiting for steam", StringComparison.Ordinal);
                var start = loco.transform.position;
                float went = 0;
                while (went < 45 && Vector3.Distance(loco.transform.position, start) < 4)
                {
                    works.Force(13f, goodLevel);
                    yield return new WaitForSeconds(1);
                    went += 1;
                }
                Check($"firing: on a {kind} move it goes on by itself with steam back", stillWaiting && Vector3.Distance(loco.transform.position, start) >= 4,
                    $"still waiting at 4 bar: {stillWaiting}; {Vector3.Distance(loco.transform.position, start):F1} m in {went:F0} s at 13 bar; status '{s.Engineer.Status}'");
                s.SetRoad(true, 0);
                for (var i = 0; i < 25 && Mathf.Abs(loco.GetForwardSpeed()) > 0.05f; i++)
                {
                    works.Force(13f, goodLevel);
                    yield return new WaitForSeconds(1);
                }
            }
            Check("firing: low steam is warned of", said.Any(n => n.StartsWith("steam is down", StringComparison.Ordinal)), string.Join(" | ", said));

            // Water out of sight, the train running: warns the firing player without stopping the train.
            // Just in the bottom of the glass, over the crown sheet: under it the boiler would blow up.
            var lowLevel = Enumerable.Range(0, 200).Select(i => i / 200f).FirstOrDefault(l => crew.GlassAt(l) >= 0.05f);
            works.Force(13f, goodLevel);
            s.SetRoad(true, 15 / 3.6);
            for (var i = 0; i < 40 && Mathf.Abs(loco.GetForwardSpeed()) < 1.5f; i++)
                yield return new WaitForSeconds(1);
            float dry = 0;
            var slowed = false;
            while (dry < 10)
            {
                works.Force(13f, lowLevel);
                yield return new WaitForSeconds(1);
                dry += 1;
                Listen();
                if (Mathf.Abs(loco.GetForwardSpeed()) < 1.0f)
                    slowed = true;
            }
            var dryStatus = s.Engineer.Status;
            Check("firing: water out of sight warns without stopping the train",
                !slowed && !(dryStatus ?? "").StartsWith("Water out of sight", StringComparison.Ordinal) && said.Any(n => n == "the water is out of sight in the glass"),
                $"after {dry:F0} s at level {lowLevel:F2} (reads {crew.GlassReadForTest:F2} of the glass); status '{dryStatus}'; {loco.GetForwardSpeed() * 3.6f:F1} km/h");
            works.Force(13f, goodLevel);

            // The fire out.
            if (works.Firebox != null && lit)
            {
                works.Firebox.extinguishExtIn.ExternalValueUpdate(1f);
                for (var i = 0; i < 8; i++)
                {
                    works.Force(13f, goodLevel);
                    yield return new WaitForSeconds(1);
                    Listen();
                }
                works.Firebox.extinguishExtIn.ExternalValueUpdate(0f);
                for (var i = 0; i < 6; i++)
                {
                    works.Force(13f, goodLevel);
                    yield return new WaitForSeconds(1);
                    Listen();
                }
                Check("firing: a fire gone out is warned of and left out", works.Firebox.fireOnReadOut.Value < 0.5f && said.Any(n => n.StartsWith("the fire is out", StringComparison.Ordinal)), $"fire on {works.Firebox.fireOnReadOut.Value:F0}; {string.Join(" | ", said)}");
                works.Firebox.ignitionExtIn.ExternalValueUpdate(1f);
                yield return new WaitForSeconds(2);
                works.Firebox.ignitionExtIn.ExternalValueUpdate(0f);
            }
            else
            {
                Line($"firing: the fire as Realistic Firing reads it: lit {crew.FireLitForTest?.ToString() ?? "unknown"}, glass {crew.GlassReadForTest:F2}");
                Check("firing: Realistic Firing's readings reach the engineer", api == null || crew.FireLitForTest == true, $"lit {crew.FireLitForTest?.ToString() ?? "unknown"}");
            }

            // Handing back leaves everything as the player has it.
            works.Force(13f, goodLevel);
            works.SetHands(0.5f, 0.2f, 0.6f);
            hands = works.Hands;
            s.Stop(secure: true);
            yield return new WaitForSeconds(4);
            Check("firing: hand-back leaves the fire and the water alone", works.Hands == hands && (api == null || Mode() == "Off"), $"{works.Hands} (was {hands}); fireman {Mode()}");

            // Crew, then back to the player, with the engineer driving.
            crew.PlayerFires = false;
            s.SetRoad(true, 10 / 3.6);
            for (var i = 0; i < 8; i++)
                yield return new WaitForSeconds(1);
            var crewMode = Mode();
            var damperByCrew = works.Damper?.Value ?? -1;
            crew.PlayerFires = true;
            yield return new WaitForSeconds(3);
            Check("firing: the button works with the engineer driving", api != null ? crewMode != "Off" && Mode() == "Off" : damperByCrew > 0.99f, $"crew: fireman {crewMode}, damper {damperByCrew:F2}; you: fireman {Mode()}");
            s.Stop(secure: true);
            yield return new WaitForSeconds(4);
            yield return ClearSpawned(cars);

            // The setting.
            var before = Main.Settings.PlayerFiresNewEngineers;
            Main.Settings.PlayerFiresNewEngineers = true;
            var other = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { Livery("LocoS060") }, new List<bool> { false }, world.Network.Tracks[track.Track], true, true)?.FirstOrDefault();
            yield return new WaitForSeconds(3);
            var fresh = other != null ? Host.SessionFor(other, true) : null;
            Check("firing: the setting starts new engineers on You", fresh?.Steam != null && fresh.Steam.PlayerFires, fresh == null ? "no session" : "");
            Main.Settings.PlayerFiresNewEngineers = before;
            if (other != null)
                yield return ClearSpawned(new[] { other });
        }

        private static void Check(string name, bool ok, string detail) => (ok ? (Action<string, string>)Pass : Fail)(name, detail);

        /// <summary>The Fire button pressed through the app entries the Comms Tablet calls.</summary>
        private static IEnumerator FireButtonPart()
        {
            var loco = SpawnLoco("LocoS060");
            var diesel = SpawnLoco("LocoDE2");
            yield return new WaitForSeconds(3);
            if (loco == null || diesel == null)
            {
                Fail("fire button", "no locos");
                yield break;
            }
            yield return OffTheLocos(diesel);
            var s = Host.SessionFor(loco, true);
            var d = Host.SessionFor(diesel, true);
            StartupHelper.Startup(loco);
            yield return new WaitForSeconds(5);
            s.StopHere();
            d.StopHere();
            TabletUi.Chosen = loco;
            TabletUi.Page = TabletTab.Engineers;
            var holder = new GameObject("AIEngineer self-test view", typeof(RectTransform), typeof(Canvas));
            var region = (RectTransform)holder.transform;
            region.sizeDelta = new Vector2(TabletSkin.W, TabletSkin.H);
            var placed = new Rect[64];
            var redrawn = 0;
            var view = CommsTabletApp.Open(region, holder, () => redrawn++, (i, r, active) => placed[i] = active ? r : default, _ => { }, placed.Length, false);
            CommsTabletApp.Shown(view, true);
            yield return new WaitForSeconds(1.5f);
            CommsTabletApp.Draw(view);
            yield return null;
            CommsTabletApp.Draw(view);
            var drawn = TabletPages.FireButtons.TryGetValue(loco, out var button);
            var dieselHasNone = !TabletPages.FireButtons.ContainsKey(diesel);
            var slot = drawn ? Array.FindIndex(placed, r => r.Contains(button.center)) : -1;
            Check("fire button: on a steam loco's card, none on a diesel's", drawn && slot >= 0 && dieselHasNone, $"merged {CommsTabletLink.Merged}; rect {button}; slot {slot}; diesel listed {TabletUi.Engineers.Contains(diesel)}");
            var pressed = false;
            var back = true;
            if (slot >= 0)
            {
                CommsTabletApp.Pressed(view, slot);
                CommsTabletApp.Draw(view);
                pressed = s.Steam.PlayerFires;
                CommsTabletApp.Draw(view);
                CommsTabletApp.Pressed(view, Array.FindIndex(placed, r => r.Contains(button.center)));
                CommsTabletApp.Draw(view);
                back = s.Steam.PlayerFires;
            }
            Check("fire button: a press gives the fire to the player, another to the crew", pressed && !back, $"after one press {pressed}, after two {back}; faults {CommsTabletApp.Faults}");
            var installed = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "CommsTablet");
            Check("fire button: merged when the Comms Tablet is here", !installed || CommsTabletLink.Merged, $"installed {installed}, merged {CommsTabletLink.Merged}");
            CommsTabletApp.Close(view);
            UnityEngine.Object.Destroy(holder);
            s.Stop(secure: true);
            d.Stop(secure: true);
            yield return new WaitForSeconds(2);
            yield return ClearSpawned(new[] { loco, diesel });
        }

        /// <summary>
        /// Diesel-mechanical self-test: DM3 (two 3-speed boxes, 7-gear ladder,
        /// retarder) on the level and on a climb, and DM1U (single N+6 box,
        /// starting from Neutral). Checks upshifting, downshifting on stop,
        /// zero power-shift damage, and zero over-rev.
        /// </summary>
        private static IEnumerator Dm3Part()
        {
            var world = Host.World;
            var level = LevelTracks(world);
            var climbs = Climbs(world);
            var levelTrack = level.FirstOrDefault(c => c.Length >= 800) ?? level.FirstOrDefault();
            var climbTrack = climbs.FirstOrDefault(c => c.Grade >= 0.010 && c.Grade <= 0.020 && c.Length >= 400);

            yield return Caught("dm3: level run", RunManualGearbox(world, "dm3: level run", levelTrack, "LocoDM3", hoppers: 1, targetKmh: 45, meters: 350, seconds: 120, startNeutral: false, isLevel: true, expectedBoxes: 2, expectedGears: 7, maxRpmLimit: 1050, maxRatioExpected: 9.5f));
            yield return Caught("dm3: grade climb", RunManualGearbox(world, "dm3: grade climb", climbTrack, "LocoDM3", hoppers: 1, targetKmh: 35, meters: 220, seconds: 140, startNeutral: false, isLevel: false, expectedBoxes: 2, expectedGears: 7, maxRpmLimit: 1050, maxRatioExpected: 15.5f));
            yield return Caught("dm1u: neutral start and run", RunManualGearbox(world, "dm1u: neutral start and run", levelTrack, "LocoDM1U", hoppers: 0, targetKmh: 35, meters: 200, seconds: 90, startNeutral: true, isLevel: true, expectedBoxes: 1, expectedGears: 6, maxRpmLimit: 2250, maxRatioExpected: 11.0f));
        }

        private static IEnumerator RunManualGearbox(
            World world,
            string name,
            Slope slope,
            string liveryId,
            int hoppers,
            double targetKmh,
            double meters,
            float seconds,
            bool startNeutral,
            bool isLevel,
            int expectedBoxes,
            int expectedGears,
            float maxRpmLimit,
            float maxRatioExpected)
        {
            if (slope == null || Livery(liveryId) == null)
            {
                Fail(name, slope == null ? "no free track" : $"no {liveryId} livery");
                yield break;
            }
            yield return BuildTrain(world, slope, new[] { liveryId }, hoppers, fromLowEnd: true, level: isLevel);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't place {liveryId} on {slope.Name}");
                yield break;
            }
            var loco = cars.First(c => c.IsLoco);
            var s = Host.SessionFor(loco, true);
            if (s == null || s.Unsupported != null || s.Gearbox == null)
            {
                Fail(name, s == null ? "no session" : s.Unsupported ?? "no manual gearbox rig");
                yield return ClearSpawned(cars);
                yield break;
            }
            Check($"{name}: gearbox rig", s.Gearbox.Model.BoxCount == expectedBoxes && s.Gearbox.Model.Ladder.Count == expectedGears,
                $"{loco.ID} ({liveryId}): {s.Gearbox.Summary()}");

            var flow = loco.SimController.simFlow;
            var transmissions = flow.OrderedSimComps.OfType<SmoothTransmission>().ToList();
            var inputs = flow.OrderedSimComps.OfType<ManualTransmissionInput>().ToList();
            var direct = flow.OrderedSimComps.OfType<DieselEngineDirect>().FirstOrDefault();
            var directDrive = flow.OrderedSimComps.OfType<DieselEngineDirectDrive>().FirstOrDefault();
            var rpmPort = direct != null ? direct.engineRpm : directDrive?.engineRpmReadOut;
            var configuredMaxRpm = direct != null ? direct.engineRpmMaxReadOut.Value : (directDrive != null ? directDrive.engineRpmMax : 0f);
            var configuredIdleRpm = direct != null ? direct.engineIdleRpmNormalizedReadOut.Value * configuredMaxRpm : (directDrive != null ? directDrive.engineRpmIdle : 0f);

            if (startNeutral && inputs.Count > 0)
            {
                inputs[0].controlExtIn.ExternalValueUpdate(0f);
                yield return new WaitForSeconds(1.5f);
            }

            yield return HeldOnItsBrakes(s, cars);
            float startRatio = 1f;
            for (var i = 0; i < transmissions.Count; i++)
                startRatio *= transmissions[i].gearRatioReadOut.Value;
            if (startNeutral)
                Check($"{name}: started in neutral", startRatio <= 0.01f, $"start ratio {startRatio:F2}");

            var dmg = loco.GetComponent<DV.Damage.DamageController>();
            var hasMechPt = dmg != null && dmg.mechanicalPT != null;
            var mechBefore = hasMechPt ? dmg.mechanicalPT.HealthPercentage : -1f;

            // Latch EVERY sim-tick power-shift damage pulse and peak RPM directly from port updates
            // so 0.25 s polling and final settling can never miss a transient spike.
            float latchedPowerShiftDmg = 0f;
            float latchedPeakRpm = rpmPort != null ? rpmPort.Value : 0f;
            int shiftEvents = 0;
            Action<float> onRpm = v => { if (v > latchedPeakRpm) latchedPeakRpm = v; };
            if (rpmPort != null)
                rpmPort.ValueUpdatedInternally += onRpm;
            var dmgHandlers = new List<(Port port, Action<float> handler)>();
            var shiftHandlers = new List<(Port port, Action<float> handler)>();
            foreach (var st in transmissions)
            {
                Action<float> onDmg = v => { if (v > 0f) latchedPowerShiftDmg += v; };
                st.generatedDamageReadOut.ValueUpdatedInternally += onDmg;
                dmgHandlers.Add((st.generatedDamageReadOut, onDmg));
                Action<float> onShift = v => { if (v > 0.5f) shiftEvents++; };
                st.gearChangeInProgressReadOut.ValueUpdatedInternally += onShift;
                shiftHandlers.Add((st.gearChangeInProgressReadOut, onShift));
            }

            s.SetRoad(true, targetKmh / 3.6);
            double run = 0;
            float elapsed = 0f, peakSpeed = 0f, lowestRatio = float.MaxValue;
            var derailed = false;

            while (elapsed < seconds && run < meters)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = loco.GetForwardSpeed();
                run += Math.Max(0, v) * 0.25;
                peakSpeed = Mathf.Max(peakSpeed, Math.Abs(v) * 3.6f);
                float combined = 1f;
                for (var i = 0; i < transmissions.Count; i++)
                    combined *= transmissions[i].gearRatioReadOut.Value;
                if (combined > 0.1f && Math.Abs(v) > 0.5f)
                    lowestRatio = Mathf.Min(lowestRatio, combined);
                if (cars.Any(c => c == null || c.derailed))
                {
                    derailed = true;
                    break;
                }
                if (Mathf.Abs(elapsed % 10f) < 0.2f)
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F0} run={2:F0} m v={3:F1} km/h ratio={4:F1} rpm={5:F0} thr={6:F2} | {7}",
                        name, elapsed, run, v * 3.6f, combined, rpmPort != null ? rpmPort.Value : 0f, s.Controls.Throttle, s.Engineer.Status));
            }

            // Command a stop and let it brake and downshift to rest (listeners stay active through final settling!).
            s.SetRoad(true, 0);
            float stopWait = 0f;
            while (stopWait < 40f && Math.Abs(loco.GetForwardSpeed()) > 0.15f)
            {
                yield return new WaitForSeconds(0.25f);
                stopWait += 0.25f;
            }
            yield return new WaitForSeconds(3.0f);

            // Detach listeners after final settling.
            if (rpmPort != null)
                rpmPort.ValueUpdatedInternally -= onRpm;
            foreach (var h in dmgHandlers)
                h.port.ValueUpdatedInternally -= h.handler;
            foreach (var h in shiftHandlers)
                h.port.ValueUpdatedInternally -= h.handler;

            var mechAfter = hasMechPt ? dmg.mechanicalPT.HealthPercentage : -1f;
            var mechLoss = hasMechPt ? mechBefore - mechAfter : 1f;
            float endRatio = 1f;
            for (var i = 0; i < transmissions.Count; i++)
                endRatio *= transmissions[i].gearRatioReadOut.Value;
            var firstRatio = (float)s.Gearbox.Model.FirstGearRatio;
            // Match stock DieselEngineDirect.cs:212 over-rev threshold (engineRpm > engineRpmMax) with numerical tolerance only.
            var rpmLimit = configuredMaxRpm > 1f ? Mathf.Min(maxRpmLimit, configuredMaxRpm + 1f) : maxRpmLimit;

            var ok = !derailed
                && hasMechPt
                && rpmPort != null
                && configuredMaxRpm > 1f
                && latchedPeakRpm > configuredIdleRpm * 1.1f
                && latchedPeakRpm <= rpmLimit
                && shiftEvents > 0
                && run >= meters * 0.9
                && lowestRatio <= maxRatioExpected
                && endRatio >= firstRatio - 0.5f
                && latchedPowerShiftDmg == 0f
                && mechLoss < 0.005f
                && Math.Abs(loco.GetForwardSpeed()) < 0.3f;

            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0}: {1:F0}/{2:F0} m in {3:F0} s, peak {4:F1} km/h, shifts {5}, lowest ratio {6:F1} (end {7:F1} vs 1st {8:F1}), peak {9:F0}/{10:F0} RPM, power-shift dmg {11:F1}, mech loss {12:P2}, end v {13:F1} km/h, derailed {14}",
                slope.Name, run, meters, elapsed, peakSpeed, shiftEvents, lowestRatio, endRatio, firstRatio, latchedPeakRpm, rpmLimit, latchedPowerShiftDmg, mechLoss, loco.GetForwardSpeed() * 3.6f, derailed);
            Check(name, ok, detail);

            s.Stop(secure: true);
            yield return new WaitForSeconds(2);
            yield return ClearSpawned(cars);
        }

        // ---- Driving whistle / horn signals ----

        private static IEnumerator WhistlePart()
        {
            var world = Host.World;
            var net = world.Network;
            world.ScanCars();

            // 1. Verify streamed crossing discovery around real stations with level crossings.
            var beforeCrossings = net.Crossings.CrossingCount;
            foreach (var st in new[] { "MF", "HB", "GF" })
            {
                if (net.Crossings.CrossingCount > 0)
                    break;
                var idx = Array.FindIndex(net.TrackStations, s => string.Equals(s, st, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    var wp = net.WorldPointAt(new TrackPosition(idx, net.Graph.Length(idx) * 0.5));
                    PlayerManager.TeleportPlayer(wp + Vector3.up * 3f + Vector3.right * 12f, Quaternion.identity, null, useRotation: false);
                    yield return new WaitForSecondsRealtime(8f);
                }
            }
            Check("whistle: streamed crossing index", net.Crossings.CrossingCount > 0,
                $"crossings {net.Crossings.CrossingCount} (initial {beforeCrossings}), track entries {net.Crossings.TrackEntryCount}");

            // 2. DE2 end-to-end: forward start, crossing, station approach, stop, back up, setting toggle.
            yield return Caught("whistle: DE2 signals", RunDieselWhistleTest(world));

            // 3. S060 steam whistle: forward start, stop, back up, clean release.
            yield return Caught("whistle: S060 signals", RunSteamWhistleTest(world));
        }

        private static bool FindMainToYardApproach(World world, out int mainTrack, out bool fromStartToEnd, out int yardTrack)
        {
            var net = world.Network;
            var graph = net.Graph;
            mainTrack = -1;
            fromStartToEnd = true;
            yardTrack = -1;
            for (var t = 0; t < net.Tracks.Length; t++)
            {
                if (net.TrackStations[t] != null)
                    continue;
                var len = graph.Length(t);
                if (len < 450.0 || world.Occupancy.IsOccupied(t, int.MinValue))
                    continue;
                foreach (var end in new[] { TrackEnd.End, TrackEnd.Start })
                {
                    var y = FindAdjacentClearYardTrack(world, t, end);
                    if (y >= 0)
                    {
                        mainTrack = t;
                        fromStartToEnd = end == TrackEnd.End;
                        yardTrack = y;
                        return true;
                    }
                }
            }
            return false;
        }

        private static int FindAdjacentClearYardTrack(World world, int mainTrack, TrackEnd end)
        {
            var net = world.Network;
            var graph = net.Graph;
            foreach (var link in graph.Links(mainTrack, end))
            {
                var n = link.Track;
                if (net.TrackStations[n] != null && graph.Length(n) >= 60.0 && !world.Occupancy.IsOccupied(n, int.MinValue))
                    return n;
                if (graph.Length(n) <= 45.0)
                {
                    var otherEnd = link.End == TrackEnd.Start ? TrackEnd.End : TrackEnd.Start;
                    foreach (var l2 in graph.Links(n, otherEnd))
                    {
                        var y = l2.Track;
                        if (y != mainTrack && net.TrackStations[y] != null && graph.Length(y) >= 60.0 && !world.Occupancy.IsOccupied(y, int.MinValue))
                            return y;
                    }
                }
            }
            return -1;
        }

        private static IEnumerator RunDieselWhistleTest(World world)
        {
            var net = world.Network;
            if (!FindMainToYardApproach(world, out var mainTrack, out var towardEnd, out var yardTrack))
            {
                Fail("whistle: DE2 approach setup", "no clear main-line track leading into a clear yard track");
                yield break;
            }
            var mainLen = net.Graph.Length(mainTrack);
            var yardLen = net.Graph.Length(yardTrack);
            var stationName = net.TrackStations[yardTrack];
            var spawnOffset = towardEnd ? mainLen - 320.0 : 320.0;
            var spawnWorld = net.WorldPointAt(new TrackPosition(mainTrack, spawnOffset));

            PlayerManager.TeleportPlayer(spawnWorld + Vector3.right * 12f + Vector3.up * 3f, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(8f);
            // Recompute after TeleportPlayer + WorldMover shift so both positions share the same shifted frame.
            var yardEntryPos = net.WorldPointAt(new TrackPosition(mainTrack, towardEnd ? mainLen - 5.0 : 5.0));

            var track = net.Tracks[mainTrack];
            var de2 = Livery("LocoDE2");
            List<TrainCar> cars = null;
            foreach (var flip in new[] { false, true })
            {
                var spawned = CarSpawner.Instance.SpawnCarTypesOnTrackStrict(new List<TrainCarLivery> { de2 }, track, false, true, spawnOffset, flip);
                if (spawned == null || spawned.Count == 0)
                    continue;
                yield return new WaitForSeconds(1f);
                var toYard = yardEntryPos - spawned[0].transform.position;
                toYard.y = 0f;
                if (Vector3.Dot(spawned[0].transform.forward, toYard) > 0f)
                {
                    cars = spawned;
                    break;
                }
                yield return ClearSpawned(spawned);
            }
            if (cars == null)
            {
                Fail("whistle: DE2 spawn", $"couldn't spawn DE2 facing {stationName} on {track.name}");
                yield break;
            }

            var loco = cars[0];
            var prevSetting = Main.Settings.WhistleSignals;
            Main.Settings.WhistleSignals = true;
            Session s = null;
            try
            {
                loco.brakeSystem?.SetHandbrakePosition(0f);
                StartupHelper.Startup(loco);
                yield return new WaitForSeconds(6f);
                world.ScanCars();

                s = Host.SessionFor(loco, true);
                var horn = loco.SimController?.controlsOverrider?.Horn;
                Check("whistle: DE2 has HornControl", s != null && s.Controls.HasHorn && horn != null,
                    $"{loco.ID} HasHorn={s?.Controls.HasHorn}");

                // Ensure there is an indexed crossing ~140 m ahead along this approach stretch so Crossing is exercised end-to-end.
                var crossingOffset = towardEnd ? spawnOffset + 140.0 : spawnOffset - 140.0;
                var crossingMapPt = net.MapPointAt(new TrackPosition(mainTrack, crossingOffset));
                net.Crossings.AddCandidatePoint(crossingMapPt);

                s.WhistleHistoryForTest.Clear();
                s.Engineer.SetWaypoints();
                s.Engineer.Enqueue(new Waypoint(new TrackPosition(yardTrack, yardLen * 0.5), WaypointAction.Stop) { Label = stationName });

                var peakHorn = 0f;
                var startT = Time.time;
                while (Time.time - startT < 110f)
                {
                    peakHorn = Mathf.Max(peakHorn, Helper.Sounding(horn));
                    if (s.Engineer.Queue.Count == 0 && Math.Abs(loco.GetForwardSpeed()) < 0.1f && !s.WhistleActive)
                        break;
                    if (loco.derailed)
                        break;
                    yield return null;
                }
                yield return new WaitForSeconds(3.5f);

                var signals = s.WhistleHistoryForTest.Select(x => x.Signal).ToList();
                var summary = string.Join(", ", signals);
                Line($"whistle DE2 approach ({track.name} -> {stationName}): signals=[{summary}], peakHorn={peakHorn:F2}, active={s.WhistleActive}, hornNow={Helper.Sounding(horn):F2}");

                Check("whistle: DE2 ForwardStart", signals.Contains(DrivingSignal.ForwardStart), $"signals=[{summary}]");
                Check("whistle: DE2 Crossing", signals.Contains(DrivingSignal.Crossing), $"signals=[{summary}]");
                Check("whistle: DE2 Station", signals.Contains(DrivingSignal.Station), $"signals=[{summary}] (target {stationName})");
                // It stops on a yard track, where the one short is left out (#248).
                Check("whistle: DE2 no Stop in the yard", !signals.Contains(DrivingSignal.Stop), $"signals=[{summary}]");
                Check("whistle: DE2 HornControl sounded and released", peakHorn > 0.8f && !s.WhistleActive && Helper.Sounding(horn) < 0.05f,
                    $"peak={peakHorn:F2}, active={s.WhistleActive}, now={Helper.Sounding(horn):F2}");

                // Backing up -> BackStart, then Stop() mid-signal must release horn immediately.
                // In a yard, starts are spaced by WhistleDirector.YardStartGapSeconds (#248).
                var lastStart = s.WhistleHistoryForTest.Where(x => x.Signal == DrivingSignal.ForwardStart).Select(x => x.Time).DefaultIfEmpty(Time.time).Max();
                var gapLeft = (float)WhistleDirector.YardStartGapSeconds + 1f - (Time.time - lastStart);
                if (gapLeft > 0f)
                    yield return new WaitForSeconds(gapLeft);
                var beforeBack = s.WhistleHistoryForTest.Count;
                var backPeak = 0f;
                s.SetYard(false, 40.0);
                var backT = Time.time;
                while (Time.time - backT < 12f)
                {
                    backPeak = Mathf.Max(backPeak, Helper.Sounding(horn));
                    if (s.WhistleHistoryForTest.Count > beforeBack && backPeak > 0.8f)
                        break;
                    yield return null;
                }
                var backSignals = s.WhistleHistoryForTest.Skip(beforeBack).Select(x => x.Signal).ToList();
                s.Stop(secure: true);
                yield return null;
                Check("whistle: DE2 BackStart and cancel release",
                    backSignals.Contains(DrivingSignal.BackStart) && backPeak > 0.8f && !s.WhistleActive && Helper.Sounding(horn) < 0.05f,
                    $"back=[{string.Join(", ", backSignals)}], peak={backPeak:F2}, activeAfterStop={s.WhistleActive}, hornAfterStop={Helper.Sounding(horn):F2}");

                // Setting toggle off -> silent.
                yield return new WaitForSeconds(2f);
                Main.Settings.WhistleSignals = false;
                var beforeOff = s.WhistleHistoryForTest.Count;
                var offPeak = 0f;
                s.SetRoad(true, 15.0 / 3.6);
                var offT = Time.time;
                while (Time.time - offT < 6f)
                {
                    offPeak = Mathf.Max(offPeak, Helper.Sounding(horn));
                    yield return null;
                }
                Check("whistle: setting off stays silent",
                    s.WhistleHistoryForTest.Count == beforeOff && offPeak < 0.05f && !s.WhistleActive,
                    $"newSignals={s.WhistleHistoryForTest.Count - beforeOff}, peak={offPeak:F2}");
            }
            finally
            {
                Main.Settings.WhistleSignals = prevSetting;
                s?.Stop(secure: true);
            }
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator RunSteamWhistleTest(World world)
        {
            var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 500);
            if (level == null || Livery("LocoS060") == null)
            {
                Fail("whistle: S060 setup", level == null ? "no free level track" : "no LocoS060 livery");
                yield break;
            }
            yield return BuildTrain(world, level, new[] { "LocoS060" }, hoppers: 0, fromLowEnd: true, level: true);
            var cars = builtCars;
            if (cars == null)
            {
                Fail("whistle: S060 spawn", $"couldn't place S060 on {level.Name}");
                yield break;
            }

            var loco = cars[0];
            var prevSetting = Main.Settings.WhistleSignals;
            Main.Settings.WhistleSignals = true;
            Session s = null;
            try
            {
                s = Host.SessionFor(loco, true);
                var horn = loco.SimController?.controlsOverrider?.Horn;
                var sound = new WhistleSound(loco);
                yield return HeldOnItsBrakes(s, cars);
                // Wait briefly for boiler pressure if cold.
                for (var w = 0; w < 20 && s.Steam != null && s.Steam.Pressure < 5f; w++)
                    yield return new WaitForSeconds(1f);

                s.WhistleHistoryForTest.Clear();
                var peakHorn = 0f;
                var peakFlow = 0f;
                s.SetRoad(true, 20.0 / 3.6);
                var t0 = Time.time;
                while (Time.time - t0 < 35f)
                {
                    peakHorn = Mathf.Max(peakHorn, Helper.Sounding(horn));
                    peakFlow = Mathf.Max(peakFlow, (float)sound.Level(Time.time));
                    if (Math.Abs(loco.GetForwardSpeed()) >= 3.0f && s.WhistleHistoryForTest.Any(x => x.Signal == DrivingSignal.ForwardStart))
                        break;
                    yield return null;
                }

                // Stop -> Stop signal, then release.
                s.SetRoad(true, 0);
                var t1 = Time.time;
                while (Time.time - t1 < 35f)
                {
                    peakHorn = Mathf.Max(peakHorn, Helper.Sounding(horn));
                    peakFlow = Mathf.Max(peakFlow, (float)sound.Level(Time.time));
                    if (Math.Abs(loco.GetForwardSpeed()) < 0.1f && s.WhistleHistoryForTest.Any(x => x.Signal == DrivingSignal.Stop) && !s.WhistleActive)
                        break;
                    yield return null;
                }
                yield return new WaitForSeconds(2.5f);
                var releasedAfterStop = !s.WhistleActive && Helper.Sounding(horn) < 0.05f;

                // Back up -> BackStart.
                s.SetYard(false, 30.0);
                var t2 = Time.time;
                while (Time.time - t2 < 15f)
                {
                    peakHorn = Mathf.Max(peakHorn, Helper.Sounding(horn));
                    peakFlow = Mathf.Max(peakFlow, (float)sound.Level(Time.time));
                    if (s.WhistleHistoryForTest.Any(x => x.Signal == DrivingSignal.BackStart))
                        break;
                    yield return null;
                }

                var signals = s.WhistleHistoryForTest.Select(x => x.Signal).ToList();
                var summary = string.Join(", ", signals);
                Line($"whistle S060 ({level.Name}): signals=[{summary}], peakHorn={peakHorn:F2}, peakSound={peakFlow:F2} ({sound.Source}), releasedAfterStop={releasedAfterStop}");
                Check("whistle: S060 ForwardStart, Stop, BackStart",
                    signals.Contains(DrivingSignal.ForwardStart)
                    && signals.Contains(DrivingSignal.Stop)
                    && signals.Contains(DrivingSignal.BackStart)
                    && peakHorn > 0.8f
                    && releasedAfterStop,
                    $"signals=[{summary}], peakHorn={peakHorn:F2}, peakSound={peakFlow:F2} ({sound.Source}), released={releasedAfterStop}");
            }
            finally
            {
                Main.Settings.WhistleSignals = prevSetting;
                s?.Stop(secure: true);
            }
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        // ---- Bail-off and light-engine braking (#119) ----

        private static IEnumerator BailAndLightPart()
        {
            var world = Host.World;
            world.ScanCars();
            var rb = BrakesMod.Active;
            Line($"bail: RealisticBrakes.Active={rb}");

            var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 900) ?? LevelTracks(world).FirstOrDefault();
            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.012)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 300);

            yield return Caught("bail: light S282 + tender (dry)", RunLightBrakeTest(world, "bail: light S282 + tender (dry)", level, new[] { "LocoS282A", "LocoS282B" }, wetness: 0f, runMeters: 450, muPair: false));
            yield return Caught("bail: light S282 + tender (wet)", RunLightBrakeTest(world, "bail: light S282 + tender (wet)", level, new[] { "LocoS282A", "LocoS282B" }, wetness: 0.5f, runMeters: 450, muPair: false));
            SetWetness(0f);
            yield return Caught("bail: light S282 + tender (grade hold)", RunLightGradeHoldTest(world, "bail: light S282 + tender (grade hold)", grade, new[] { "LocoS282A", "LocoS282B" }));
            yield return Caught("bail: light S060", RunLightBrakeTest(world, "bail: light S060", level, new[] { "LocoS060" }, wetness: 0f, runMeters: 350, muPair: false));
            yield return Caught("bail: light DE2", RunLightBrakeTest(world, "bail: light DE2", level, new[] { "LocoDE2" }, wetness: 0f, runMeters: 350, muPair: false));
            yield return Caught("bail: light MU pair (2x DE2)", RunLightBrakeTest(world, "bail: light MU pair (2x DE2)", level, new[] { "LocoDE2", "LocoDE2" }, wetness: 0f, runMeters: 350, muPair: true));
            yield return Caught("bail: S282 + 10 cars", RunTrainBailTest(world, "bail: S282 + 10 cars", level, new[] { "LocoS282A", "LocoS282B" }, carsCount: 10, runMeters: 620));
            // 38 t switcher on 800 t loaded train with engine bailed off: allow up to 6 m past mark.
            yield return Caught("bail: DE2 + 10 cars", RunTrainBailTest(world, "bail: DE2 + 10 cars", level, new[] { "LocoDE2" }, carsCount: 10, runMeters: 620, maxOvershoot: 6.0));
            yield return Caught("bail: DE6 + 10 cars", RunTrainBailTest(world, "bail: DE6 + 10 cars", level, new[] { "LocoDE6" }, carsCount: 10, runMeters: 780));
            SetWetness(0f);
        }

        private static IEnumerator RunLightBrakeTest(World world, string name, Slope slope, string[] liveries, float wetness, double runMeters, bool muPair)
        {
            if (slope == null)
            {
                Fail(name, "no clear level track");
                yield break;
            }
            SetWetness(wetness);
            yield return BuildTrain(world, slope, liveries, hoppers: 0, fromLowEnd: true, level: true);
            var cars = builtCars;
            if (cars == null || cars.Count < liveries.Length)
            {
                Fail(name, $"couldn't spawn {string.Join("+", liveries)} on {slope.Name}");
                yield break;
            }
            if (muPair && cars.Count >= 2)
            {
                foreach (var c in new[] { cars[0].frontCoupler, cars[0].rearCoupler })
                    if (c != null && c.IsCoupled() && c.coupledTo.train == cars[1])
                        DV.MultipleUnit.MultipleUnitModule.ConnectCablesOfConnectedCouplersIfMultipleUnitSupported(c, c.coupledTo);
                yield return null;
            }

            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 20 && s.Steam != null && s.Steam.Pressure < 6f; w++)
                yield return new WaitForSeconds(1f);

            var startState = s.Read();
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var goalOffset = Math.Max(20.0, Math.Min(world.Network.Graph.Length(frontPos.Track) - 20.0,
                frontPos.Offset + runMeters * (int)frontOut));
            var goalPos = new TrackPosition(frontPos.Track, goalOffset);

            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(goalPos, WaypointAction.Stop) { Label = "light mark" });

            var ov = loco.SimController?.controlsOverrider;
            var peakSpeed = 0f;
            var peakAuto = 0f;
            var peakInd = 0f;
            var peakEngCyl = 0f;
            var peakSecondCyl = 0f;
            var derailed = false;
            var secondCar = cars.FirstOrDefault(c => c != null && c != loco);
            var elapsed = 0f;
            while (elapsed < 180f)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed) peakSpeed = v;
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                var indVal = ov?.IndependentBrake != null ? ov.IndependentBrake.Value : 0f;
                if (autoVal > peakAuto) peakAuto = autoVal;
                if (indVal > peakInd) peakInd = indVal;
                var engCyl = BrakesMod.CylinderPressure(loco);
                if (engCyl > peakEngCyl) peakEngCyl = engCyl;
                if (secondCar != null)
                {
                    var secondCyl = BrakesMod.CylinderPressure(secondCar);
                    if (secondCyl > peakSecondCyl) peakSecondCyl = secondCyl;
                }
                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
            }
            yield return new WaitForSeconds(2f);

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == goalPos.Track ? (endFront.Offset - goalPos.Offset) * (int)frontOut : double.NaN;
            var ok = !derailed
                && peakSpeed * 3.6f >= 15f
                && peakAuto <= 0.05f
                && peakEngCyl >= 0.5f
                && (!muPair || peakSecondCyl >= 0.5f)
                && !double.IsNaN(overshoot)
                && overshoot >= -15.0 && overshoot <= 8.0;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0}: rb={1}, hasTrainBrake={2}, locoMassShare={3:F2}, peak={4:F1} km/h, peakAuto={5:F2}, peakInd={6:F2}, peakEngCyl={7:F2} bar, peak2ndCyl={8:F2} bar, overshoot={9:F1} m, derailed={10}",
                slope.Name, BrakesMod.Active, endState.Controls.HasTrainBrake, endState.LocoMassShare,
                peakSpeed * 3.6f, peakAuto, peakInd, peakEngCyl, peakSecondCyl, overshoot, derailed);
            Check(name, ok, detail);

            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator RunLightGradeHoldTest(World world, string name, Slope slope, string[] liveries)
        {
            if (slope == null)
            {
                Fail(name, "no clear grade track");
                yield break;
            }
            yield return BuildTrain(world, slope, liveries, hoppers: 0, fromLowEnd: true, level: false);
            var cars = builtCars;
            if (cars == null || cars.Count < liveries.Length)
            {
                Fail(name, $"couldn't spawn on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            s.Engineer.SetWaypoints(); // holding with empty queue
            yield return new WaitForSeconds(3f);

            var startPos = Abs(loco);
            var ov = loco.SimController?.controlsOverrider;
            var peakAuto = 0f;
            var maxDrift = 0f;
            var minCyl = float.MaxValue;
            for (var t = 0f; t < 10f; t += 0.25f)
            {
                yield return new WaitForSeconds(0.25f);
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                if (autoVal > peakAuto) peakAuto = autoVal;
                var drift = Vector3.Distance(Abs(loco), startPos);
                if (drift > maxDrift) maxDrift = drift;
                var cyl = BrakesMod.CylinderPressure(loco);
                if (cyl < minCyl) minCyl = cyl;
            }
            var ok = peakAuto <= 0.05f && maxDrift < 0.5f && minCyl >= 0.5f;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} ({1:F2}%): rb={2}, peakAuto={3:F2}, minEngCyl={4:F2} bar, maxDrift={5:F2} m",
                slope.Name, slope.Grade * 100, BrakesMod.Active, peakAuto, minCyl, maxDrift);
            Check(name, ok, detail);

            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator RunTrainBailTest(World world, string name, Slope slope, string[] liveries, int carsCount, double runMeters, double maxOvershoot = 4.0)
        {
            if (slope == null)
            {
                Fail(name, "no clear level track");
                yield break;
            }
            yield return BuildTrain(world, slope, liveries, hoppers: carsCount, fromLowEnd: true, level: true);
            var cars = builtCars;
            if (cars == null || cars.Count < liveries.Length + carsCount)
            {
                Fail(name, $"couldn't spawn {string.Join("+", liveries)} + {carsCount} cars on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            var startState = s.Read();
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var goalOffset = Math.Max(20.0, Math.Min(world.Network.Graph.Length(frontPos.Track) - 20.0,
                frontPos.Offset + runMeters * (int)frontOut));
            var goalPos = new TrackPosition(frontPos.Track, goalOffset);

            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(goalPos, WaypointAction.Stop) { Label = "bail mark" });

            var ov = loco.SimController?.controlsOverrider;
            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var peakSpeed = 0f;
            var peakAuto = 0f;
            var peakCarCyl = 0f;
            var peakEngCylDuringService = 0f;
            var minEngCylWhileCarsApplied = float.MaxValue;
            var settledEngCylWhileCarsApplied = float.NaN;
            var autoActiveSeconds = 0f;
            var prevCarCyl = 0f;
            var bailedSamples = 0;
            var serviceSamples = 0;
            var peakEngCylIn20m = 0f;
            var peakIndIn20m = 0f;
            var slideIn20m = 0f;
            var derailed = false;
            var elapsed = 0f;
            while (elapsed < 240f)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed) peakSpeed = v;
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                var indVal = ov?.IndependentBrake != null ? ov.IndependentBrake.Value : 0f;
                if (autoVal > peakAuto) peakAuto = autoVal;
                var engCyl = BrakesMod.CylinderPressure(loco);
                var carCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                    carCyl = Mathf.Max(carCyl, BrakesMod.CylinderPressure(freightCars[i]));
                if (carCyl > peakCarCyl) peakCarCyl = carCyl;

                // While moving (> 2 m/s) on the braking run (> 20 m before the final spot) with a service
                // application on the cars (carCyl >= 0.4 bar, autoVal > 0.05):
                // reset the settle timer on release or each new reduction step so settledEngCyl measures per-reduction pressure.
                var curState = s.Read();
                var curFront = curState.LocoFront == ConsistEnd.A ? curState.EndA : curState.EndB;
                var toStop = curFront.Track == goalPos.Track ? (goalPos.Offset - curFront.Offset) * (int)frontOut : 0.0;
                if (toStop < 160 && Mathf.RoundToInt(elapsed * 4) % 20 == 0)
                    Line($"{name} t={elapsed:F0} left={toStop:F1} m speed={v:F2} m/s target={s.Engineer.TargetSpeed:F2} grade={(curState.LocoFront == ConsistEnd.A ? curState.RiseTowardA : -curState.RiseTowardA):P3} graduated={curState.Controls.GraduatedRelease} auto={autoVal:F2} independent={indVal:F2} pipe={curState.CarPipeMin:F2} car cyl={carCyl:F2} engine cyl={engCyl:F2} status='{s.Engineer.Status}'");
                if (v > 2.0f && toStop > 20.0 && carCyl >= 0.4f && autoVal > 0.05f)
                {
                    if (carCyl > prevCarCyl + 0.25f)
                        autoActiveSeconds = 0f;
                    autoActiveSeconds += 0.25f;
                    if (engCyl > peakEngCylDuringService) peakEngCylDuringService = engCyl;
                    if (engCyl < minEngCylWhileCarsApplied) minEngCylWhileCarsApplied = engCyl;
                    if (autoActiveSeconds >= 2.0f)
                    {
                        serviceSamples++;
                        settledEngCylWhileCarsApplied = engCyl;
                        if (engCyl <= 0.35f)
                            bailedSamples++;
                    }
                }
                else
                {
                    autoActiveSeconds = 0f;
                }
                if (v > 0.5f && toStop > 0.0 && toStop <= 20.0)
                {
                    if (engCyl > peakEngCylIn20m) peakEngCylIn20m = engCyl;
                    if (indVal > peakIndIn20m) peakIndIn20m = indVal;
                    if (loco.adhesionController != null && loco.adhesionController.IsWheelSliding)
                        slideIn20m += 0.25f;
                }
                prevCarCyl = carCyl;
                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
            }
            yield return new WaitForSeconds(2f);

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == goalPos.Track ? (endFront.Offset - goalPos.Offset) * (int)frontOut : double.NaN;
            var rb = BrakesMod.Active;
            var indNotSlammed = !rb || BrakesMod.IsManualLapIndependent(loco) || peakIndIn20m <= 0.75f;
            var bailedOk = !rb || (serviceSamples >= 4 && peakCarCyl >= 0.5f
                && !float.IsNaN(settledEngCylWhileCarsApplied) && settledEngCylWhileCarsApplied <= 0.35f
                && bailedSamples * 3 >= serviceSamples * 2
                && peakEngCylIn20m <= 2.6f
                && indNotSlammed);
            var ok = !derailed
                && peakSpeed * 3.6f >= 15f
                && peakAuto >= 0.2f
                && bailedOk
                && slideIn20m <= 1.0f
                && !double.IsNaN(overshoot)
                && overshoot >= -15.0 && overshoot <= maxOvershoot;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0}: rb={1}, eq={2}, peak={3:F1} km/h, peakAuto={4:F2}, peakCarCyl={5:F2} bar, peakEngCylSvc={6:F2} bar, minEngCylSvc={7:F2} bar, settledEngCyl={8:F2} bar, bailedSamples={9}/{10}, peakEngIn20m={11:F2} bar (ind={12:F2}), slideIn20m={13:F2} s, overshoot={14:F1} m, derailed={15}",
                slope.Name, rb, rb ? (BrakesMod.Equipment(loco) ?? (BrakesMod.IsManualLapIndependent(loco) ? "S-6" : "26-L/other")) : "stock",
                peakSpeed * 3.6f, peakAuto, peakCarCyl, peakEngCylDuringService,
                minEngCylWhileCarsApplied < 100f ? minEngCylWhileCarsApplied : -1f,
                settledEngCylWhileCarsApplied, bailedSamples, serviceSamples, peakEngCylIn20m, peakIndIn20m, slideIn20m, overshoot, derailed);
            Check(name, ok, detail);

            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator BailDownhillPart()
        {
            var world = Host.World;
            world.ScanCars();
            Line($"bail_downhill: RealisticBrakes.Active={BrakesMod.Active}");
            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.012 && c.Grade <= 0.025)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 340 && c.Grade >= 0.010);
            yield return Caught("bail_downhill: S282 + 10 cars downhill",
                RunDownhillBailTest(world, "bail_downhill: S282 + 10 cars downhill", grade, new[] { "LocoS282A", "LocoS282B" }, carsCount: 10, limitKmh: 25.0, runMeters: 700.0));
        }

        private static IEnumerator LoadedApproachesPart()
        {
            var world = Host.World;
            world.ScanCars();
            var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 900) ?? LevelTracks(world).FirstOrDefault();
            if (!BrakesMod.Active)
            {
                Fail("bail_loaded", "requires Realistic Brakes");
                yield break;
            }
            yield return Caught("bail: DE2 + 10 cars",
                RunTrainBailTest(world, "bail: DE2 + 10 cars", level, new[] { "LocoDE2" }, 10, 620, maxOvershoot: 6.0));
            var saved = SetRealisticBrakesEquipment("European", everyEngineUsesSetting: true);
            try
            {
                yield return Caught("European DE2", RunEuropeanBailTest(world, "European DE2", level,
                    new[] { "LocoDE2" }, 10, 620, checkManualLapEase: false));
                yield return Caught("European S282", RunEuropeanBailTest(world, "European S282", level,
                    new[] { "LocoS282A", "LocoS282B" }, 10, 620, checkManualLapEase: true));
            }
            finally { RestoreRealisticBrakesEquipment(saved); }
        }

        private static IEnumerator BailExtraPart()
        {
            var world = Host.World;
            world.ScanCars();
            Line($"bail_extra: RealisticBrakes.Active={BrakesMod.Active}");

            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.012 && c.Grade <= 0.025)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 340 && c.Grade >= 0.010);
            yield return Caught("bail_extra: S282 + 10 cars downhill",
                RunDownhillBailTest(world, "bail_extra: S282 + 10 cars downhill", grade, new[] { "LocoS282A", "LocoS282B" }, carsCount: 10, limitKmh: 25.0, runMeters: 700.0));

            if (BrakesMod.Active)
            {
                var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 900) ?? LevelTracks(world).FirstOrDefault();
                var savedEq = SetRealisticBrakesEquipment("European", everyEngineUsesSetting: true);
                yield return Caught("bail_extra: European DE2 + 10 cars",
                    RunEuropeanBailTest(world, "bail_extra: European DE2 + 10 cars", level, new[] { "LocoDE2" }, carsCount: 10, runMeters: 620, checkManualLapEase: false));
                yield return Caught("bail_extra: European S282 + 10 cars (manual-lap)",
                    RunEuropeanBailTest(world, "bail_extra: European S282 + 10 cars (manual-lap)", level, new[] { "LocoS282A", "LocoS282B" }, carsCount: 10, runMeters: 620, checkManualLapEase: true));
                RestoreRealisticBrakesEquipment(savedEq);
            }
        }

        private static (object Settings, System.Reflection.FieldInfo EqField, object OrigEq, System.Reflection.FieldInfo EveryField, object OrigEvery) SetRealisticBrakesEquipment(string equipmentName, bool everyEngineUsesSetting)
        {
            try
            {
                var mainType = HarmonyLib.AccessTools.TypeByName("RealisticBrakes.Main");
                var settings = mainType?.GetProperty("Settings", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null);
                if (settings == null)
                    return default;
                var eqField = settings.GetType().GetField("Equipment", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                var everyField = settings.GetType().GetField("EveryEngineUsesSetting", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                var origEq = eqField?.GetValue(settings);
                var origEvery = everyField?.GetValue(settings);
                if (eqField != null)
                    eqField.SetValue(settings, Enum.Parse(eqField.FieldType, equipmentName));
                if (everyField != null)
                    everyField.SetValue(settings, everyEngineUsesSetting);
                var accept = settings.GetType().GetMethod("AcceptLoaded", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                accept?.Invoke(settings, null);
                return (settings, eqField, origEq, everyField, origEvery);
            }
            catch (Exception e)
            {
                Line($"bail_extra: couldn't switch RealisticBrakes equipment ({e.GetType().Name}: {e.Message})");
                return default;
            }
        }

        private static void RestoreRealisticBrakesEquipment((object Settings, System.Reflection.FieldInfo EqField, object OrigEq, System.Reflection.FieldInfo EveryField, object OrigEvery) saved)
        {
            try
            {
                if (saved.Settings == null)
                    return;
                saved.EqField?.SetValue(saved.Settings, saved.OrigEq);
                saved.EveryField?.SetValue(saved.Settings, saved.OrigEvery);
                var accept = saved.Settings.GetType().GetMethod("AcceptLoaded", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                accept?.Invoke(saved.Settings, null);
            }
            catch (Exception)
            {
            }
        }

        private static IEnumerator DynamicHeatPart()
        {
            var world = Host.World;
            world.ScanCars();
            // Use the loaded downhill brake fixture. Road 5 can spawn a light engine but not this consist.
            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.012 && c.Grade <= 0.025)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 340 && c.Grade >= 0.010);
            yield return RunDownhillBailTest(world, "dynamic_heat: DE6 and 10 loads", grade,
                new[] { "LocoDE6" }, 10, 25, 700, monitorHeat: true);
        }

        private static IEnumerator RunDownhillBailTest(World world, string name, Slope slope, string[] liveries, int carsCount, double limitKmh, double runMeters, bool monitorHeat = false)
        {
            if (slope == null)
            {
                Fail(name, "no suitable Climbs() grade");
                yield break;
            }
            yield return BuildTrain(world, slope, liveries, hoppers: carsCount, fromLowEnd: false, level: false, downhill: true);
            var cars = builtCars;
            if (cars == null || cars.Count < liveries.Length + carsCount)
            {
                Fail(name, $"couldn't spawn downhill consist on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            var savedMaxSpeed = s.Engineer.Settings.MaxSpeed;
            // On a steep downgrade with Realistic Brakes, leave the spawn handbrakes on and let the
            // engineer itself charge the train line and auxiliary reservoirs before releasing them.
            if (!BrakesMod.Active)
                yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            var startState = s.Read();
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var goalPos = TrackWalker.Advance(world.Network.Graph, frontPos, frontOut, runMeters, world.SelectedBranchFunc, out var goalDir);

            s.Engineer.Settings.MaxSpeed = limitKmh / 3.6;
            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(goalPos, WaypointAction.Stop) { Label = "downhill mark" });

            var ov = loco.SimController?.controlsOverrider;
            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var peakSpeed = 0f;
            var peakAuto = 0f;
            var peakCarCyl = 0f;
            var peakEngCylDuringService = 0f;
            var minEngCylWhileCarsApplied = float.MaxValue;
            var settledEngCylWhileCarsApplied = float.NaN;
            var autoActiveSeconds = 0f;
            var prevCarCyl = 0f;
            var bailedSamples = 0;
            var serviceSamples = 0;
            var peakEngCylIn20m = 0f;
            var slideIn20m = 0f;
            var lastToStop = runMeters;
            var derailed = false;
            var elapsed = 0f;
            var motorSet = monitorHeat ? loco.SimController.simFlow.OrderedSimComps.OfType<TractionMotorSet>().FirstOrDefault() : null;
            var amps = motorSet == null ? null : AccessTools.Field(typeof(TractionMotorSet), "ampsPerTMReadOut")?.GetValue(motorSet) as Port;
            var dynamicSeconds = 0f;
            var hottest = float.NegativeInfinity;
            var maxCurrent = 0f;
            var fuseOpened = false;
            while (elapsed < (monitorHeat ? 720f : 420f))
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed) peakSpeed = v;
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                if (autoVal > peakAuto) peakAuto = autoVal;
                if (monitorHeat && s.Motors != null && amps != null)
                {
                    var brake = ov?.DynamicBrake?.Value ?? 0f;
                    fuseOpened |= s.Motors.FuseOff;
                    if (brake > 0.05f && Mathf.Abs(amps.Value) > 1f && s.Controls.Throttle < 0.01f)
                    {
                        dynamicSeconds += 0.25f;
                        hottest = Mathf.Max(hottest, s.Motors.Temperature);
                        maxCurrent = Mathf.Max(maxCurrent, Mathf.Abs(amps.Value));
                    }
                    if (elapsed % 5f == 0f)
                        Line($"DE6 {elapsed:F0}s: {v * 3.6f:F1} km/h, throttle {s.Controls.Throttle:F2}, dynamic {brake:F2}, train {autoVal:F2}, independent {ov?.IndependentBrake?.Value:F2}, {amps.Value:F1} A/motor, {s.Motors.Temperature:F1} C, fuse off {s.Motors.FuseOff}");
                }
                var engCyl = BrakesMod.CylinderPressure(loco);
                var carCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                    carCyl = Mathf.Max(carCyl, BrakesMod.CylinderPressure(freightCars[i]));
                if (carCyl > peakCarCyl) peakCarCyl = carCyl;

                var toStop = s.Engineer.Queue.Count > 0 && s.Engineer.StopAt > 0
                    ? s.Engineer.StopAt - s.Engineer.Progress
                    : lastToStop;
                if (s.Engineer.Queue.Count > 0 && s.Engineer.StopAt > 0)
                    lastToStop = toStop;
                if (toStop < 160 && Mathf.RoundToInt(elapsed * 4) % 20 == 0)
                    Line($"{name} t={elapsed:F0} left={toStop:F1} m speed={v:F2} m/s target={s.Engineer.TargetSpeed:F2} grade={(s.State.LocoFront == ConsistEnd.A ? s.State.RiseTowardA : -s.State.RiseTowardA):P3} auto={autoVal:F2} independent={ov?.IndependentBrake?.Value:F2} car cyl={carCyl:F2} engine cyl={engCyl:F2} status='{s.Engineer.Status}'");

                if (v > 2.0f && toStop > 20.0 && carCyl >= 0.4f && autoVal > 0.05f)
                {
                    if (carCyl > prevCarCyl + 0.25f)
                        autoActiveSeconds = 0f;
                    autoActiveSeconds += 0.25f;
                    if (engCyl > peakEngCylDuringService) peakEngCylDuringService = engCyl;
                    if (engCyl < minEngCylWhileCarsApplied) minEngCylWhileCarsApplied = engCyl;
                    if (autoActiveSeconds >= 2.0f)
                    {
                        serviceSamples++;
                        settledEngCylWhileCarsApplied = engCyl;
                        if (engCyl <= 0.35f)
                            bailedSamples++;
                    }
                }
                else
                {
                    autoActiveSeconds = 0f;
                }
                if (v > 0.5f && toStop > 0.0 && toStop <= 20.0)
                {
                    if (engCyl > peakEngCylIn20m) peakEngCylIn20m = engCyl;
                    if (loco.adhesionController != null && loco.adhesionController.IsWheelSliding)
                        slideIn20m += 0.25f;
                }
                prevCarCyl = carCyl;
                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
            }
            yield return new WaitForSeconds(2f);

            var stopPos = Abs(loco);
            var postStopDrift = 0f;
            for (var h = 0; h < 20; h++)
            {
                yield return new WaitForSeconds(0.25f);
                var d = Vector3.Distance(Abs(loco), stopPos);
                if (d > postStopDrift) postStopDrift = d;
            }

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == goalPos.Track
                ? (endFront.Offset - goalPos.Offset) * (int)goalDir
                : -lastToStop;
            var overLimitKmh = peakSpeed * 3.6 - limitKmh;
            var rb = BrakesMod.Active;
            // With charged auxiliary reservoirs and steep-downgrade anticipation (#131), a loaded 10-car
            // American train down Road 86 (~2.9% upper grade, 25 km/h limit) holds within 6 km/h of the
            // limit (down from +13.6 km/h at 0.18.0) and stops within 6 m of the mark without drifting.
            var ok = !derailed
                && peakSpeed * 3.6f >= 15f
                && overLimitKmh <= 6.0
                && peakAuto >= 0.2f
                && peakCarCyl >= 0.5f
                && postStopDrift < 1.0f
                && !double.IsNaN(overshoot)
                && overshoot >= -15.0 && overshoot <= 6.0;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} ({1:F2}% down, limit {2:F0} km/h): rb={3}, eq={4}, peak={5:F1} km/h (over={6:+0.0;-0.0;0.0} km/h), peakAuto={7:F2}, peakCarCyl={8:F2} bar, peakEngCylSvc={9:F2} bar, minEngCylSvc={10:F2} bar, settledEngCyl={11:F2} bar, bailedSamples={12}/{13}, peakEngIn20m={14:F2} bar, slideIn20m={15:F2} s, overshoot={16:F1} m, holdDrift={17:F2} m, derailed={18}",
                slope.Name, slope.Grade * 100, limitKmh, rb, rb ? (BrakesMod.Equipment(loco) ?? "?") : "stock",
                peakSpeed * 3.6f, overLimitKmh, peakAuto, peakCarCyl, peakEngCylDuringService,
                minEngCylWhileCarsApplied < 100f ? minEngCylWhileCarsApplied : -1f,
                settledEngCylWhileCarsApplied, bailedSamples, serviceSamples, peakEngCylIn20m, slideIn20m, overshoot, postStopDrift, derailed);
            if (monitorHeat)
                Check("DE6 loaded dynamic braking sample", dynamicSeconds >= 30 && !fuseOpened,
                    $"{dynamicSeconds:F1} s under dynamic braking, peak {maxCurrent:F1} A/motor, {hottest:F1} C, fuse opened {fuseOpened}");
            Check(name, ok, detail);

            s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator RunEuropeanBailTest(World world, string name, Slope slope, string[] liveries, int carsCount, double runMeters, bool checkManualLapEase)
        {
            if (slope == null)
            {
                Fail(name, "no clear level track");
                yield break;
            }
            yield return BuildTrain(world, slope, liveries, hoppers: carsCount, fromLowEnd: true, level: true);
            var cars = builtCars;
            if (cars == null || cars.Count < liveries.Length + carsCount)
            {
                Fail(name, $"couldn't spawn European consist on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            var locoEq = BrakesMod.Equipment(loco);
            var directRelease = BrakesMod.IsDirectRelease(loco);
            var easeOk = true;
            var easeNote = "n/a";
            if (checkManualLapEase)
            {
                // Verify WorkTrainBrake can ease (feed up via 0f) on a European graduated-release manual-lap valve
                // when pipe is under target (e.g. graduating off from 0.8 to 0.35, or countering a pipe leak).
                s.Engineer.SetOff();
                var ovEase = loco.SimController?.controlsOverrider;
                var bs = loco.brakeSystem;
                // Apply to ~0.8 (target ~4.8 bar) until pipe drops below 5.2 bar:
                for (var i = 0; i < 30 && bs != null && bs.brakePipePressure > 5.25f; i++)
                {
                    s.Controls.Apply(new ControlOutput { TrainBrake = 0.8, LocoBrake = 1.0 }, true, true, Time.time);
                    yield return new WaitForSeconds(0.25f);
                }
                var pipeBefore = bs != null ? bs.brakePipePressure : 0f;
                // Now ask for a lighter application (0.35 -> target 5.475 bar > pipeBefore + 0.12):
                // graduated-release European manual-lap must command release (0f) to raise pipe pressure toward target.
                var sawFeed = false;
                for (var i = 0; i < 12; i++)
                {
                    s.Controls.Apply(new ControlOutput { TrainBrake = 0.35, LocoBrake = 1.0 }, true, true, Time.time);
                    yield return new WaitForSeconds(0.25f);
                    if (ovEase?.Brake != null && ovEase.Brake.Value <= 0.05f)
                        sawFeed = true;
                }
                var pipeAfter = bs != null ? bs.brakePipePressure : 0f;
                easeOk = sawFeed && pipeAfter > pipeBefore + 0.08f;
                easeNote = string.Format(CultureInfo.InvariantCulture, "sawFeed={0}, pipe {1:F2}->{2:F2} bar", sawFeed, pipeBefore, pipeAfter);
                // Re-release and recharge before the running stop test.
                s.Controls.Apply(new ControlOutput { TrainBrake = 0, LocoBrake = 1.0 }, true, true, Time.time);
                for (var i = 0; i < 40 && bs != null && bs.brakePipePressure < 5.75f; i++)
                    yield return new WaitForSeconds(0.25f);
            }

            var startState = s.Read();
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var goalOffset = Math.Max(20.0, Math.Min(world.Network.Graph.Length(frontPos.Track) - 20.0,
                frontPos.Offset + runMeters * (int)frontOut));
            var goalPos = new TrackPosition(frontPos.Track, goalOffset);

            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(goalPos, WaypointAction.Stop) { Label = "euro bail mark" });

            var ov = loco.SimController?.controlsOverrider;
            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var peakSpeed = 0f;
            var peakAuto = 0f;
            var peakCarCyl = 0f;
            var peakEngCylDuringService = 0f;
            var settledEngCylWhileCarsApplied = float.NaN;
            var autoActiveSeconds = 0f;
            var prevCarCyl = 0f;
            var bailedSamples = 0;
            var serviceSamples = 0;
            var peakEngCylIn20m = 0f;
            var peakIndIn20m = 0f;
            var slideIn20m = 0f;
            var derailed = false;
            var elapsed = 0f;
            while (elapsed < 240f)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed) peakSpeed = v;
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                var indVal = ov?.IndependentBrake != null ? ov.IndependentBrake.Value : 0f;
                if (autoVal > peakAuto) peakAuto = autoVal;
                var engCyl = BrakesMod.CylinderPressure(loco);
                var carCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                    carCyl = Mathf.Max(carCyl, BrakesMod.CylinderPressure(freightCars[i]));
                if (carCyl > peakCarCyl) peakCarCyl = carCyl;

                var curState = s.Read();
                var curFront = curState.LocoFront == ConsistEnd.A ? curState.EndA : curState.EndB;
                var toStop = curFront.Track == goalPos.Track ? (goalPos.Offset - curFront.Offset) * (int)frontOut : 0.0;
                if (toStop < 160 && Mathf.RoundToInt(elapsed * 4) % 20 == 0)
                    Line($"{name} t={elapsed:F0} left={toStop:F1} m speed={v:F2} m/s target={s.Engineer.TargetSpeed:F2} grade={(curState.LocoFront == ConsistEnd.A ? curState.RiseTowardA : -curState.RiseTowardA):P3} graduated={curState.Controls.GraduatedRelease} auto={autoVal:F2} independent={indVal:F2} pipe={curState.CarPipeMin:F2} car cyl={carCyl:F2} engine cyl={engCyl:F2} status='{s.Engineer.Status}'");
                if (v > 2.0f && toStop > 20.0 && carCyl >= 0.4f && autoVal > 0.05f)
                {
                    if (carCyl > prevCarCyl + 0.25f)
                        autoActiveSeconds = 0f;
                    autoActiveSeconds += 0.25f;
                    if (engCyl > peakEngCylDuringService) peakEngCylDuringService = engCyl;
                    if (autoActiveSeconds >= 2.0f)
                    {
                        serviceSamples++;
                        settledEngCylWhileCarsApplied = engCyl;
                        if (engCyl <= 0.35f)
                            bailedSamples++;
                    }
                }
                else
                {
                    autoActiveSeconds = 0f;
                }
                if (v > 0.5f && toStop > 0.0 && toStop <= 20.0)
                {
                    if (engCyl > peakEngCylIn20m) peakEngCylIn20m = engCyl;
                    if (indVal > peakIndIn20m) peakIndIn20m = indVal;
                    if (loco.adhesionController != null && loco.adhesionController.IsWheelSliding)
                        slideIn20m += 0.25f;
                }
                prevCarCyl = carCyl;
                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
            }
            yield return new WaitForSeconds(2f);

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == goalPos.Track ? (endFront.Offset - goalPos.Offset) * (int)frontOut : double.NaN;
            var indNotSlammed = BrakesMod.IsManualLapIndependent(loco) || peakIndIn20m <= 0.75f;
            var bailedOk = serviceSamples >= 4 && peakCarCyl >= 0.5f
                && !float.IsNaN(settledEngCylWhileCarsApplied) && settledEngCylWhileCarsApplied <= 0.35f
                && bailedSamples * 3 >= serviceSamples * 2
                && peakEngCylIn20m <= 2.6f
                && indNotSlammed;
            var ok = !derailed
                && locoEq == "European"
                && !directRelease
                && easeOk
                && peakSpeed * 3.6f >= 15f
                && peakAuto >= 0.2f
                && bailedOk
                && slideIn20m <= 1.0f
                && !double.IsNaN(overshoot)
                && overshoot >= -15.0 && overshoot <= 4.0;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0}: eq={1}, directRelease={2}, ease=({3}), peak={4:F1} km/h, peakAuto={5:F2}, peakCarCyl={6:F2} bar, peakEngCylSvc={7:F2} bar, settledEngCyl={8:F2} bar, bailedSamples={9}/{10}, peakEngIn20m={11:F2} bar (ind={12:F2}), slideIn20m={13:F2} s, overshoot={14:F1} m, derailed={15}",
                slope.Name, locoEq ?? "null", directRelease, easeNote,
                peakSpeed * 3.6f, peakAuto, peakCarCyl, peakEngCylDuringService,
                settledEngCylWhileCarsApplied, bailedSamples, serviceSamples, peakEngCylIn20m, peakIndIn20m, slideIn20m, overshoot, derailed);
            Check(name, ok, detail);

            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        // ---- Icy / winter rails (Dynamic Seasons) ----

        private static bool TrySetDvSeasonsWinter(out string info)
        {
            info = "DVSeasons not loaded";
            try
            {
                var mainType = Type.GetType("DVSeasons.Mod.Main, DVSeasons", false);
                var kindType = Type.GetType("DVSeasons.Core.SeasonKind, DVSeasons.Core", false);
                if (mainType == null || kindType == null)
                    return false;
                var runtimeField = mainType.GetField("runtime", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var runtime = runtimeField?.GetValue(null);
                if (runtime == null)
                {
                    info = "DVSeasons runtime is null";
                    return false;
                }
                var setSeason = runtime.GetType().GetMethod("SetSeason", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var winter = Enum.Parse(kindType, "Winter");
                setSeason?.Invoke(runtime, new[] { winter });
                info = "DVSeasons switched to Winter";
                return setSeason != null;
            }
            catch (Exception e)
            {
                info = $"DVSeasons error: {e.GetBaseException().Message}";
                return false;
            }
        }

        private static IEnumerator IcyRailsPart()
        {
            var world = Host.World;
            world.ScanCars();

            var usedSeasons = TrySetDvSeasonsWinter(out var seasonInfo);
            Line($"icy: {seasonInfo}");
            if (usedSeasons)
            {
                // Give DVSeasons a few seconds to apply WinterWetnessEquivalent.
                for (var w = 0; w < 10 && Weather.Wetness() < 0.35f; w++)
                    yield return new WaitForSeconds(1f);
            }
            else
            {
                SetWetness(0.5f);
                yield return new WaitForSeconds(1f);
            }
            var wet = Weather.Wetness();
            Check("icy: winter rail wetness active", wet >= 0.40f, $"wetness={wet:F2} ({seasonInfo})");

            if (Part("icy"))
            {
                var level = LevelTracks(world).FirstOrDefault(c => c.Length >= 900) ?? LevelTracks(world).FirstOrDefault();
                yield return Caught("icy: DE2 winter stop", RunIcyStop(world, "icy: DE2 winter stop", level, hoppers: 0, ecsScale: 1.0f, runMeters: 620, maxOvershoot: 6.0));
                yield return Caught("icy: DE2 + 3 hoppers winter + snowdrift", RunIcyStop(world, "icy: DE2 + 3 hoppers winter + snowdrift", level, hoppers: 3, ecsScale: 0.55f, runMeters: 620, maxOvershoot: 10.0));
            }
            if (Part("icy") || Part("icygrades") || Part("icygentle"))
            {
                var gentle = Climbs(world).FirstOrDefault(c => c.Length >= 450 && c.Grade >= 0.012 && c.Grade <= 0.015)
                    ?? Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.011 && c.Grade <= 0.016);
                yield return Caught("icy: DE2 + 3 hoppers snowdrift, gentle downgrade", RunIcyStop(world, "icy: DE2 + 3 hoppers snowdrift, gentle downgrade", gentle, hoppers: 3, ecsScale: 0.55f, runMeters: 600, maxOvershoot: 5.0, downhill: true));
            }
            if (Part("icy") || Part("icygrades"))
                yield return IcySteepGrade(world, 0.55f);
            // Reproduce the extra reduction from two successive snowdrifts in #280
            // independently of test order or which cars the game reuses.
            if (Part("icydeep"))
                yield return IcySteepGrade(world, 0.55f * 0.55f);

            if (!usedSeasons)
                SetWetness(0f);
        }

        private static IEnumerator IcySteepGrade(World world, float scale)
        {
            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 450 && c.Grade >= 0.018 && c.Grade <= 0.025)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.016);
            var name = $"icy: DE2 + 3 hoppers snowdrift, downgrade ({scale:F3})";
            return Caught(name, RunIcyStop(world, name, grade, hoppers: 3, ecsScale: scale, runMeters: 600,
                maxOvershoot: 5.0, downhill: true, slidesAllowed: true, maxWheelLoss: 0.05f));
        }

        internal static bool IcyStopHeld(bool completed, float finalSpeed, float drift) =>
            completed && finalSpeed < 0.1f && drift <= 0.2f;

        private static IEnumerator RunIcyStop(World world, string name, Slope slope, int hoppers, float ecsScale, double runMeters, double maxOvershoot, bool downhill = false, bool slidesAllowed = false, float maxWheelLoss = 0.01f)
        {
            if (slope == null || Livery("LocoDE2") == null)
            {
                Fail(name, slope == null ? (downhill ? "no grade of 1 % or more, 400 m long" : "no clear level track") : "no LocoDE2 livery");
                yield break;
            }
            if (downhill)
            {
                Line(string.Format(CultureInfo.InvariantCulture, "  {0}: {1}, {2:F2} % over {3:F0} m", name, slope.Name, slope.Grade * 100, slope.Length));
                yield return BuildTrain(world, slope, new[] { "LocoDE2" }, hoppers, fromLowEnd: false, level: false, downhill: true);
            }
            else
            {
                yield return BuildTrain(world, slope, new[] { "LocoDE2" }, hoppers, fromLowEnd: true, level: true);
            }
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't spawn train on {slope.Name}");
                yield break;
            }

            var loco = cars.First(c => c.IsLoco);
            var s = Host.SessionFor(loco, true);
            var tag = hoppers == 0 ? "icy-de2" : $"icy-de2+{hoppers}c";
            LogIcyStartSample(tag, "spawned", 0f, s, loco);
            var holdSec = 0;
            yield return HeldOnItsBrakes(s, cars, sec =>
            {
                holdSec = sec;
                LogIcyStartSample(tag, "hold", sec, s, loco);
            });
            LogIcyStartSample(tag, "post-hold", holdSec + 4, s, loco);
            // Allow cold diesel auto-start (Dynamic Seasons winter requires 5-12 s continuous cranking).
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
            {
                yield return new WaitForSeconds(1f);
                LogIcyStartSample(tag, "start-wait", w + 1, s, loco);
            }

            // A despawned car can return with the last case's ECS coefficients.
            // Apply one snowdrift relative to the livery and restore before despawn.
            var initialAdhesion = s.Read().RailAdhesion;
            var originalGrip = new List<(TrainCar car, DV.ECS.Train.AdhesionControllerSystem.StaticAdhesionCalculationData data)>();
            if (ecsScale < 0.99f)
            {
                foreach (var c in cars)
                {
                    var ent = c?.entity;
                    if (ent != null && ent.IsConverted && ent.TryGetComponentData<DV.ECS.Train.AdhesionControllerSystem.StaticAdhesionCalculationData>().IsSome(out var adh))
                    {
                        originalGrip.Add((c, adh));
                        adh.wheelSlideFrictionCoef = c.carLivery.parentType.WheelSlideFrictionCoef * ecsScale;
                        adh.wheelslipFrictionCoef = c.carLivery.parentType.WheelslipFrictionCoef * ecsScale;
                        ent.SetComponentData(adh);
                    }
                }
            }

            var wheels = loco.GetComponent<DV.Damage.DamageController>()?.wheels;
            var wheelBefore = wheels != null ? wheels.HealthPercentage : 1f;
            var startPos = s.Read();
            var frontPos = startPos.LocoFront == ConsistEnd.A ? startPos.EndA : startPos.EndB;
            var frontOut = startPos.LocoFront == ConsistEnd.A ? startPos.OutwardA : startPos.OutwardB;
            var goalOffset = Math.Max(20.0, Math.Min(world.Network.Graph.Length(frontPos.Track) - 20.0,
                frontPos.Offset + runMeters * (int)frontOut));
            var plannedRun = Math.Abs(goalOffset - frontPos.Offset);
            var goalPos = new TrackPosition(frontPos.Track, goalOffset);
            // Don't require overspeed to pass. The local grade at the top
            // of Road 86 limits the train to 15 km/h for most of this run.
            var descent = startPos.LocoFront == ConsistEnd.A ? -startPos.RiseTowardA : startPos.RiseTowardA;
            var minPeak = downhill ? Math.Min(20, 3.6 * Engineer.SnowDowngradeSpeed(startPos.RailAdhesion, descent)) : 20;
            var furthestPast = 0.0;
            Line($"{name}: start {frontPos}, mark {goalPos}, planned {plannedRun:F1} m, adhesion {initialAdhesion:F2} to {startPos.RailAdhesion:F2}");

            s.Engineer.SetWaypoints();
            var mark = new Waypoint(goalPos, WaypointAction.Stop) { Label = "icy mark" };
            s.Engineer.Enqueue(mark);
            var completed = false;

            var minAdhesion = 1.0;
            var peakSpeed = 0f;
            var peakSlide = 0f;
            var slidingSeconds = 0f;
            var standingSlide = 0f;
            var underway = false;
            var brakingSandSeen = false;
            var derailed = false;
            var elapsed = 0f;
            var lastDiagSec = -1;
            var spikeLogs = 0;
            var lastBrakeTrace = -1;
            var slideLogs = 0;
            while (elapsed < 220f)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var st = s.State;
                var front = st.LocoFront == ConsistEnd.A ? st.EndA : st.EndB;
                if (downhill && st.OnTrack)
                    furthestPast = front.Track == goalPos.Track
                        ? Math.Max(furthestPast, (front.Offset - goalPos.Offset) * (int)frontOut)
                        : double.PositiveInfinity;
                if (st.RailAdhesion > 0 && st.RailAdhesion < minAdhesion)
                    minAdhesion = st.RailAdhesion;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v >= Engineer.StandingSpeed)
                    underway = true;
                if (v > peakSpeed)
                    peakSpeed = v;
                if (v * 3.6f > 60f && spikeLogs < 8)
                {
                    spikeLogs++;
                    var rbv = loco.rb != null ? loco.rb.velocity : Vector3.zero;
                    Line(string.Format(CultureInfo.InvariantCulture,
                        "  {0} [spike t={1:F2}s]: v={2:F1} km/h rbv=({3:F1},{4:F1},{5:F1}) wheel={6:P2} derailed={7} status='{8}'",
                        tag, elapsed, v * 3.6f, rbv.x, rbv.y, rbv.z,
                        wheels != null ? wheels.HealthPercentage : -1f, loco.derailed, s.Engineer.Status));
                }
                var secNow = (int)elapsed;
                if (secNow > lastDiagSec && (!s.Controls.EngineRunning || secNow <= 15) && secNow <= 90)
                {
                    lastDiagSec = secNow;
                    LogIcyStartSample(tag, "drive", elapsed, s, loco);
                }
                var slide = 0f;
                var carSlide = 0f;
                foreach (var c in cars)
                {
                    if (c == null || c.derailed)
                        derailed = true;
                    if (c?.adhesionController != null && c.adhesionController.wheelSlide > slide)
                        slide = c.adhesionController.wheelSlide;
                    if (c != null && c != loco && c.adhesionController != null && c.adhesionController.wheelSlide > carSlide)
                        carSlide = c.adhesionController.wheelSlide;
                }
                if (slide > peakSlide)
                    peakSlide = slide;
                if (slide > 0.05f)
                {
                    slidingSeconds += 0.25f;
                    // At departure individual cars shift as their hand brakes
                    // release. Count every slide after the first movement,
                    // including any creep or wheel lock at the destination.
                    if (!underway)
                        standingSlide += 0.25f;
                    if (slideLogs < 60)
                    {
                        // Every slide sample: when, how fast, on which brake, loco or cars.
                        slideLogs++;
                        var sov = loco.SimController?.controlsOverrider;
                        Line(string.Format(CultureInfo.InvariantCulture,
                            "  {0} [slide t={1:F2}s]: v={2:F2} km/h train={3:F2} loco={4:F2} slideLoco={5:F2} slideCars={6:F2} status='{7}'",
                            tag, elapsed, v * 3.6f, sov?.Brake != null ? sov.Brake.Value : -1f, sov?.IndependentBrake != null ? sov.IndependentBrake.Value : -1f,
                            loco.adhesionController != null ? loco.adhesionController.wheelSlide : -1f, carSlide, s.Engineer.Status));
                    }
                }
                if (s.Controls.Sanding && s.Controls.Throttle < 0.02f && v > 0.5f)
                    brakingSandSeen = true;
                if (secNow > lastBrakeTrace && secNow > 15)
                {
                    // The braking as it goes: what each brake is set to and what slides, loco or cars.
                    lastBrakeTrace = secNow;
                    var ov = loco.SimController?.controlsOverrider;
                    Line(string.Format(CultureInfo.InvariantCulture,
                        "  {0} [brk t={1}s]: v={2:F1} target={3:F1} km/h toStop={4:F0} m train={5:F2} loco={6:F2} thr={7:F2} sand={8} adh={9:F2} slideLoco={10:F2} slideCars={11:F2} grade={13:F2}% status='{12}'",
                        tag, secNow, v * 3.6f, s.Engineer.TargetSpeed * 3.6, s.Engineer.StopAt - s.Engineer.Progress,
                        ov?.Brake != null ? ov.Brake.Value : -1f, ov?.IndependentBrake != null ? ov.IndependentBrake.Value : -1f,
                        s.Controls.Throttle, s.Controls.Sanding, s.State.RailAdhesion,
                        loco.adhesionController != null ? loco.adhesionController.wheelSlide : -1f, carSlide, s.Engineer.Status,
                        s.State.RiseTowardA * (s.State.LocoFront == ConsistEnd.A ? 100 : -100)));
                }
                if (derailed)
                    break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f)
                {
                    completed = mark.Outcome == OrderOutcome.Done;
                    break;
                }
            }
            var atRest = Abs(loco);
            yield return new WaitForSeconds(2f);

            var endState = s.Read();
            var finalSpeed = Mathf.Abs(loco.GetForwardSpeed());
            var drift = Vector3.Distance(atRest, Abs(loco));
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == goalPos.Track
                ? (endFront.Offset - goalPos.Offset) * (int)frontOut
                : double.NaN;
            var wheelLoss = wheels != null ? wheelBefore - wheels.HealthPercentage : 0f;
            var expectedMaxAdhesion = ecsScale < 0.99f ? 0.40 : 0.65;
            var ok = !derailed && endState.OnTrack && IcyStopHeld(completed, finalSpeed, drift)
                && frontPos.Track == slope.Track && Math.Abs(plannedRun - runMeters) < 1
                && (ecsScale >= 0.99f || originalGrip.Count == cars.Count)
                && minAdhesion <= expectedMaxAdhesion
                && peakSpeed * 3.6f >= minPeak
                && brakingSandSeen
                && !double.IsNaN(overshoot)
                && overshoot >= (downhill ? -5.0 : -15.0)
                && furthestPast <= maxOvershoot
                && overshoot <= maxOvershoot
                && (slidesAllowed || (downhill
                    ? standingSlide <= 4.0f && slidingSeconds - standingSlide <= 1.0f
                    : slidingSeconds <= 3.0f))
                && wheelLoss <= maxWheelLoss;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} ({1:F0} m): minAdhesion={2:F2}, peak={3:F1} km/h, overshoot={4:F1} m, peakSlide={5:F2}, sliding={6:F2} s, brakeSand={7}, wheelLoss={8:P2}, derailed={9}, status='{10}'",
                slope.Name, plannedRun, minAdhesion, peakSpeed * 3.6f, overshoot, peakSlide, slidingSeconds, brakingSandSeen, wheelLoss, derailed, s.Engineer.Status);
            if (downhill)
                detail += $", minPeak={minPeak:F1} km/h, furthestPast={furthestPast:F1} m, slideWhileStandingAtStart={standingSlide:F2} s";
            Check(name, ok, detail + $", completed={completed}, outcome={mark.Outcome}, elapsed={elapsed:F1}s, final={finalSpeed:F2} m/s, drift={drift:F2} m");

            foreach (var pair in originalGrip)
                if (pair.car != null && pair.car.entity != null && pair.car.entity.IsConverted)
                    pair.car.entity.SetComponentData(pair.data);
            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        /// <summary>Logs starter, RPM, fuel, fuse, engine temperature, and DVSeasons cold-start state for icy-rails diagnosis.</summary>
        private static void LogIcyStartSample(string tag, string phase, float sec, Session s, TrainCar loco)
        {
            try
            {
                var sim = loco?.SimController;
                var flow = sim?.SimulationFlow;
                var ov = sim?.controlsOverrider;
                var direct = flow?.OrderedSimComps.OfType<DieselEngineDirect>().FirstOrDefault();
                var fusesTotal = flow?.AllFuses.Count ?? 0;
                var fusesOn = 0;
                if (flow != null)
                {
                    for (var i = 0; i < flow.AllFuses.Count; i++)
                        if (flow.AllFuses[i].State)
                            fusesOn++;
                }
                var starterVal = ov?.Starter != null ? ov.Starter.Value : float.NaN;
                var starterBlocked = ov?.Starter != null && ov.Starter.IsControlBlocked;
                var engineOnReader = ov?.EngineOnReader != null && ov.EngineOnReader.IsOn;
                var rpm = direct != null ? direct.engineRpm.Value : float.NaN;
                var ign = direct != null ? direct.ignitionExtIn.Value : float.NaN;
                var fuel = direct != null ? direct.fuel.Value : float.NaN;
                var temp = direct != null && direct.temperature.IsConnected ? direct.temperature.Value : float.NaN;
                var starterFuse = direct != null && direct.engineStarterFuseRef.State;
                var broken = direct != null ? direct.isBrokenReadOut.Value : float.NaN;
                var emgOff = direct != null ? direct.emergencyEngineOffExtIn.Value : float.NaN;
                var water = direct != null ? direct.intakeWaterContent.Value : float.NaN;
                var cold = ReadDvSeasonsColdStartState(direct);
                var vKmh = loco != null ? loco.GetForwardSpeed() * 3.6f : 0f;
                var wheels = loco?.GetComponent<DV.Damage.DamageController>()?.wheels;
                var wh = wheels != null ? wheels.HealthPercentage : -1f;
                Line(string.Format(CultureInfo.InvariantCulture,
                    "  {0} [{1} t={2:F0}s]: on={3} starter={4:F2}(blk={5},ign={6:F2}) rpm={7:F1} fuel={8:F1} fuse={9}({10}/{11}) temp={12:F1} brk={13:F0} emg={14:F0} h2o={15:F2} v={16:F1} wh={17:P2} cold=[{18}] status='{19}'",
                    tag, phase, sec, engineOnReader, starterVal, starterBlocked, ign, rpm, fuel, starterFuse, fusesOn, fusesTotal,
                    temp, broken, emgOff, water, vKmh, wh, cold, s.Engineer.Status));
            }
            catch (Exception e)
            {
                Line($"  {tag} [{phase} t={sec:F0}s]: diag error: {e.GetBaseException().Message}");
            }
        }

        private static string ReadDvSeasonsColdStartState(SimComponent engine)
        {
            if (engine == null)
                return "no-engine";
            try
            {
                Type ctrlType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(asm.GetName().Name, "DVSeasons", StringComparison.OrdinalIgnoreCase))
                        continue;
                    ctrlType = asm.GetType("DVSeasons.Mod.ColdPowertrainController");
                    if (ctrlType != null)
                        break;
                }
                if (ctrlType == null)
                    return "no-dvseasons";
                const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var active = ctrlType.GetField("active", any)?.GetValue(null);
                if (active == null)
                    return "inactive";
                var ambient = ctrlType.GetField("ambient", any)?.GetValue(active);
                var ignore = ctrlType.GetField("IgnoreVanillaColdStarts", any)?.GetValue(active);
                var starts = ctrlType.GetField("starts", any)?.GetValue(active);
                if (starts == null)
                    return string.Format(CultureInfo.InvariantCulture, "amb={0:F1} ignVan={1} no-starts", ambient, ignore);
                var tryGet = starts.GetType().GetMethod("TryGetValue");
                var args = new object[] { engine, null };
                var found = tryGet != null && (bool)tryGet.Invoke(starts, args) && args[1] != null;
                if (!found)
                    return string.Format(CultureInfo.InvariantCulture, "amb={0:F1} ignVan={1} unregistered", ambient, ignore);
                var st = args[1];
                var stType = st.GetType();
                var coldAttempt = stType.GetField("ColdAttempt", any)?.GetValue(st);
                var cranking = stType.GetField("Cranking", any)?.GetValue(st);
                var held = stType.GetField("Held", any)?.GetValue(st);
                var req = stType.GetField("Required", any)?.GetValue(st);
                var rem = stType.GetField("Remaining", any)?.GetValue(st);
                var blockT = stType.GetField("BlockTemperature", any)?.GetValue(st);
                return string.Format(CultureInfo.InvariantCulture,
                    "amb={0:F1} ignVan={1} cold={2} crank={3} held={4:F2}/{5:F2} rem={6:F2} blkT={7:F1}",
                    ambient, ignore, coldAttempt, cranking, held, req, rem, blockT);
            }
            catch (Exception e)
            {
                return "err:" + e.GetBaseException().Message;
            }
        }

        // ---- Downhill departure, mid-grade restart, handbrake, and shut-cock checks (#131) ----
        // Judges departure safety only: waits held (< 1.0 m for 10c/10c+hb; < 15 m or clean HoldCharge
        // refusal for 20c), no throttle with hand brakes on, all hand brakes off before moving, and
        // peak speed <= 35 km/h on a 25 km/h limit. Stopping accuracy past each mark is recorded but
        // not judged here; that is tracked separately in #135 ("Engineer stops past its mark on a
        // steep downgrade with a loaded train under Realistic Brakes").

        private static Slope SteadyLightDownhill(World world)
        {
            Slope Find(double minSpawn, double maxSpawn)
            {
                Slope best = null;
                var bestDiff = double.PositiveInfinity;
                for (var t = 0; t < world.Network.Tracks.Length; t++)
                {
                    var track = world.Network.Tracks[t];
                    var set = track.GetKinkedPointSet();
                    if (set == null || set.points == null || set.points.Length < 8 || set.span < 340 || world.Occupancy.IsOccupied(t, int.MinValue))
                        continue;
                    double YAt(double s) => set.points[Math.Max(0, Math.Min(set.points.Length - 1, set.GetPointIndexForSpan(s)))].position.y;
                    var span = set.span;
                    var y0 = YAt(0);
                    var y1 = YAt(span);
                    var rising = y1 > y0;
                    // Check monotonic descent across quarters by actual span distance.
                    var q1 = YAt(span * 0.25);
                    var q2 = YAt(span * 0.50);
                    var q3 = YAt(span * 0.75);
                    var mono = rising
                        ? (y0 < q1 && q1 < q2 && q2 < q3 && q3 < y1)
                        : (y0 > q1 && q1 > q2 && q2 > q3 && q3 > y1);
                    if (!mono)
                        continue;
                    // Exact spawn zone for S282 + Tender + 2 empty hoppers (length = 88 m, 30 m from high end).
                    var sStart = rising ? span - 118.0 : 30.0;
                    var spawnGrade = (rising ? YAt(sStart + 88.0) - YAt(sStart) : YAt(sStart) - YAt(sStart + 88.0)) / 88.0;
                    if (spawnGrade < minSpawn || spawnGrade > maxSpawn)
                        continue;
                    var diff = Math.Abs(spawnGrade - 0.010);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        var middle = set.points[set.points.Length / 2].position;
                        best = new Slope
                        {
                            Track = t,
                            Length = span,
                            Grade = spawnGrade,
                            Rising = rising,
                            Name = track.name,
                            Middle = new Vector3((float)middle.x, (float)middle.y, (float)middle.z),
                        };
                    }
                }
                return best;
            }

            return Find(0.008, 0.012) ?? Find(0.006, 0.0135);
        }

        // Compare the Period setup with the achievable ten-load descent.
        // Read the brakes and grade without releasing any hand brakes.
        private static IEnumerator GradeForcePart()
        {
            var world = Host.World;
            world.ScanCars();
            var grade = Climbs(world).First(c => c.Length >= 400 && c.Grade >= 0.012 && c.Grade <= 0.025);
            foreach (var count in new[] { 10, 20 })
            {
                yield return BuildTrain(world, grade, new[] { "LocoS282A", "LocoS282B" }, count, false, false, downhill: true);
                var cars = builtCars;
                var loco = cars.First(c => c.IsLoco);
                var state = Host.SessionFor(loco, true).Read();
                double pull = 0, brakes = 0, rolling = 0, adhesion = 0;
                foreach (var car in cars)
                {
                    var type = car.carLivery.parentType;
                    var mass = car.massController.TotalMass;
                    var bogies = car.Bogies.Sum(b => b.rb.mass);
                    var power = Session.IsPower(car);
                    var perKg = type.brakes.MaxBrakingForcePerBogie / 11500.0;
                    var rigging = power ? 1 : type.mass / (double)mass;
                    var capacity = perKg * bogies * rigging;
                    var limit = mass * 9.81 * type.WheelSlideFrictionCoef * state.RailAdhesion;
                    var slope = car.transform.forward.y * Math.Sign(Vector3.Dot(car.transform.forward, loco.transform.forward));
                    pull -= mass * 9.81 * slope;
                    brakes += Math.Min(capacity, limit);
                    rolling += mass * 9.81 * type.RollingResistanceCoef;
                    adhesion += limit;
                    if (power || car == cars.First(c => !Session.IsPower(c)))
                        Line($"grade_force {car.carLivery.id} {BrakesMod.Equipment(car)} empty={type.mass:F0} mass={mass:F0} bogies={bogies:F0} perKg={perKg:F4} rigging={rigging:F3} capacity={capacity:F0} grip={limit:F0} rr={type.RollingResistanceCoef:F5}");
                }
                Check($"grade_force {count}", CountHandbrakes(cars) >= count && pull > 0 && brakes > 0,
                    $"{grade.Name} mass={state.TrainMass:F0} pull={pull:F0} brake={brakes:F0} grip={adhesion:F0} rolling={rolling:F0} reserve={brakes+rolling-pull:F0} N, wetness={Weather.Wetness():F2} timeScale={Time.timeScale:F2} dt={Time.fixedDeltaTime:F5}");
                yield return ClearSpawned(cars);
            }
        }

        private static IEnumerator DownhillRestartPart(bool loadedOnly = false)
        {
            var world = Host.World;
            world.ScanCars();
            Line($"downhill_restart: RealisticBrakes.Active={BrakesMod.Active}");
            var grade = Climbs(world).FirstOrDefault(c => c.Length >= 400 && c.Grade >= 0.012 && c.Grade <= 0.025)
                ?? Climbs(world).FirstOrDefault(c => c.Length >= 340 && c.Grade >= 0.010);
            var steepTopGrade = Climbs(world).LastOrDefault(c => c.Length >= 340 && c.Grade >= 0.007 && c.Grade <= 0.012)
                ?? Climbs(world).LastOrDefault(c => c.Length >= 340 && c.Grade >= 0.005 && c.Grade <= 0.014);
            var lightGrade = SteadyLightDownhill(world);

            yield return Caught("downhill_restart: S282 + 10 cars mid-grade restart",
                RunDownhillRestartTest(world, "downhill_restart: S282 + 10 cars mid-grade restart", grade, carsCount: 10, limitKmh: 25.0, mark1Meters: 300.0, leg2Meters: 400.0, setOneHandbrakeAtMark1: false));
            yield return Caught("downhill_restart: S282 + 20 cars mid-grade restart",
                RunDownhillRestartTest(world, "downhill_restart: S282 + 20 cars mid-grade restart", grade, carsCount: 20, limitKmh: 25.0, mark1Meters: 300.0, leg2Meters: 400.0, setOneHandbrakeAtMark1: false));
            if (loadedOnly)
                yield break;
            yield return Caught("downhill_restart: S282 + 10 cars with 1 handbrake set",
                RunDownhillRestartTest(world, "downhill_restart: S282 + 10 cars with 1 handbrake set", grade, carsCount: 10, limitKmh: 25.0, mark1Meters: 300.0, leg2Meters: 400.0, setOneHandbrakeAtMark1: true));
            yield return Caught("downhill_restart: S282 + 10 cars steep restart (hb 0->N->0)",
                RunDownhillPreparedRestartTest(world, "downhill_restart: S282 + 10 cars steep restart (hb 0->N->0)", grade, loadedHoppers: 10, emptyHoppers: 0, limitKmh: 25.0, runMeters: 400.0, expectedMinHb: 8));
            yield return Caught("downhill_restart: S282 + 2 empty cars steep 2-hb restart (hb 0->2->0)",
                RunDownhillPreparedRestartTest(world, "downhill_restart: S282 + 2 empty cars steep 2-hb restart (hb 0->2->0)", steepTopGrade, loadedHoppers: 0, emptyHoppers: 2, limitKmh: 25.0, runMeters: 300.0, expectedMinHb: 2));
            yield return Caught("downhill_restart: S282 + 2 empty cars independent hold (hb 0->0->0)",
                RunDownhillPreparedRestartTest(world, "downhill_restart: S282 + 2 empty cars independent hold (hb 0->0->0)", lightGrade, loadedHoppers: 0, emptyHoppers: 2, limitKmh: 25.0, runMeters: 300.0, expectedMinHb: 0));
            yield return Caught("downhill_restart: S282 + 10 cars shut angle cock",
                RunDownhillShutCockTest(world, "downhill_restart: S282 + 10 cars shut angle cock", grade, carsCount: 10, limitKmh: 25.0));
        }

        private static IEnumerator DownhillRestartIndPart()
        {
            var world = Host.World;
            world.ScanCars();
            Line($"downhill_restart_ind: RealisticBrakes.Active={BrakesMod.Active}");
            var steepTopGrade = Climbs(world).LastOrDefault(c => c.Length >= 340 && c.Grade >= 0.007 && c.Grade <= 0.012)
                ?? Climbs(world).LastOrDefault(c => c.Length >= 340 && c.Grade >= 0.005 && c.Grade <= 0.014);
            var lightGrade = SteadyLightDownhill(world);
            Line($"downhill_restart_ind: steepTop={steepTopGrade?.Name} (mean={steepTopGrade?.Grade * 100:F2}%), light={lightGrade?.Name} (mean={lightGrade?.Grade * 100:F2}%)");

            yield return Caught("downhill_restart: S282 + 2 empty cars steep 2-hb restart (hb 0->2->0)",
                RunDownhillPreparedRestartTest(world, "downhill_restart: S282 + 2 empty cars steep 2-hb restart (hb 0->2->0)", steepTopGrade, loadedHoppers: 0, emptyHoppers: 2, limitKmh: 25.0, runMeters: 300.0, expectedMinHb: 2));
            yield return Caught("downhill_restart: S282 + 2 empty cars independent hold (hb 0->0->0)",
                RunDownhillPreparedRestartTest(world, "downhill_restart: S282 + 2 empty cars independent hold (hb 0->0->0)", lightGrade, loadedHoppers: 0, emptyHoppers: 2, limitKmh: 25.0, runMeters: 300.0, expectedMinHb: 0));
        }

        private static int CountHandbrakes(List<TrainCar> cars)
        {
            var n = 0;
            for (var i = 0; i < cars.Count; i++)
                if (cars[i]?.brakeSystem != null && cars[i].brakeSystem.hasHandbrake && cars[i].brakeSystem.handbrakePosition > 0.01f)
                    n++;
            return n;
        }

        private static bool IsAirWaitStatus(string status) =>
            status.StartsWith("Charging", StringComparison.Ordinal)
            || status.StartsWith("Releasing", StringComparison.Ordinal)
            || status.StartsWith("Taking off", StringComparison.Ordinal)
            || status.StartsWith("Setting ", StringComparison.Ordinal)
            || status.StartsWith("Stopping before", StringComparison.Ordinal);

        private static bool IsHoldChargeRefusal(Session s, TrainCar loco, bool derailed) =>
            !derailed
            && s.Engineer.Queue.Count == 0
            && Mathf.Abs(loco.GetForwardSpeed()) < 0.3f
            && (s.Engineer.Status ?? "").StartsWith("Can't hold the train to charge", StringComparison.Ordinal)
            && (s.LastNote ?? "").IndexOf("while its reservoirs charge", StringComparison.Ordinal) >= 0;

        private static string DescentPower(TrainCar loco, Session session)
        {
            var drive = loco.SimController?.wheelslipController?.DrivingForce;
            var force = drive == null ? double.NaN : Math.Abs(drive.generatedForce) / 1000.0;
            return $"thr={session.Controls.Throttle:F2} drive={force:F1}kN wheelPower={force * Math.Abs(loco.GetForwardSpeed()):F1}kW bailRequested={session.Controls.BailRequested}";
        }

        private static IEnumerator RunDownhillRestartTest(World world, string name, Slope slope, int carsCount, double limitKmh, double mark1Meters, double leg2Meters, bool setOneHandbrakeAtMark1)
        {
            if (slope == null)
            {
                Fail(name, "no suitable Climbs() grade");
                yield break;
            }
            yield return BuildTrain(world, slope, new[] { "LocoS282A", "LocoS282B" }, hoppers: carsCount, fromLowEnd: false, level: false, downhill: true);
            var cars = builtCars;
            if (cars == null || cars.Count < 2 + carsCount)
            {
                Fail(name, $"couldn't spawn S282 + {carsCount} cars on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            var savedMaxSpeed = s.Engineer.Settings.MaxSpeed;
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            var startPos1 = Abs(loco);
            var startState = s.Read();
            var startGrade = startState.LocoFront == ConsistEnd.A ? startState.RiseTowardA : -startState.RiseTowardA;
            var initDownhill = startGrade < -0.004;
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var mark1 = TrackWalker.Advance(world.Network.Graph, frontPos, frontOut, mark1Meters, world.SelectedBranchFunc, out var goalDir1);

            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var rearCar = freightCars.Count > 0 ? freightCars[freightCars.Count - 1] : null;
            var ov = loco.SimController?.controlsOverrider;
            var hbInitial = CountHandbrakes(cars);
            Line($"{name}: {slope.Name}, mass={startState.TrainMass:F0} kg, engine={BrakesMod.Equipment(loco)}, cars={string.Join("/", freightCars.Select(BrakesMod.Equipment).Distinct())}, graduatedRelease={startState.Controls.GraduatedRelease}, gradePull={startState.GradePull:F0} resistance={startState.FullBrakeResistance:F0} N, wetness={Weather.Wetness():F2}, fixedDeltaTime={Time.fixedDeltaTime:F5}, timeScale={Time.timeScale:F2}");
            var maxAllowedDrift = carsCount >= 20 ? 15.0f : 1.0f;

            var wp1 = new Waypoint(mark1, WaypointAction.Stop) { Label = "mid-grade mark 1" };
            s.Engineer.Settings.MaxSpeed = limitKmh / 3.6;
            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(wp1);

            var derailed = false;
            var leg1Elapsed = 0f;
            var initWaiting = true;
            var initChargeSec = 0f;
            var maxInitDrift = 0f;
            var maxInitSpeed = 0f;
            var hbDuringInitCharge = hbInitial;
            var hbAtDepart1 = -1;
            var throttleWithHb1 = 0;
            var movedWithHb1 = 0;
            var everFast1 = false;
            var sawOffRoute1 = false;
            var peakSpeed1 = 0f;
            while (leg1Elapsed < 600f)
            {
                yield return new WaitForSeconds(0.5f);
                leg1Elapsed += 0.5f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed1) peakSpeed1 = v;
                if (v > 2.0f) everFast1 = true;
                var drift1 = Vector3.Distance(Abs(loco), startPos1);
                if (leg1Elapsed % 10 == 0)
                    Line($"stop trace ({carsCount}c) t={leg1Elapsed:F0} left={s.Engineer.StopAt - s.Engineer.Progress:F1} v={v:F2} target={s.Engineer.TargetSpeed:F2} grade={s.State.RiseTowardA:P2} train={ov?.Brake?.Value:F2} independent={ov?.IndependentBrake?.Value:F2} hb={CountHandbrakes(cars)} pipe={s.State.CarPipeMin:F2} aux={s.State.CarAuxMin:F2} engCyl={BrakesMod.CylinderPressure(loco):F2} carCyl={s.State.CarCylinderMax:F2} {DescentPower(loco, s)} {s.Engineer.Status}");
                var hb = CountHandbrakes(cars);
                var status = s.Engineer.Status ?? "";
                var isAirWait = IsAirWaitStatus(status);
                var minAux = float.MaxValue;
                for (var i = 0; i < freightCars.Count; i++)
                {
                    var a = BrakesMod.AuxiliaryPressure(freightCars[i]);
                    if (!float.IsNaN(a) && a < minAux) minAux = a;
                }
                if (hb > 0 && s.Controls.Throttle > 0.02f) throttleWithHb1++;
                if (hb > 0 && v > 0.50f) movedWithHb1++;
                if (status.StartsWith("Off the route", StringComparison.Ordinal) || status.StartsWith("Past the waypoint", StringComparison.Ordinal))
                    sawOffRoute1 = true;

                if (initWaiting)
                {
                    if (isAirWait || (initDownhill && minAux < 4.6f && BrakesMod.Active) || hb > 0)
                    {
                        initChargeSec += 0.5f;
                        hbDuringInitCharge = hb;
                        if (drift1 > maxInitDrift) maxInitDrift = drift1;
                        if (v > maxInitSpeed) maxInitSpeed = v;
                    }
                    else
                    {
                        initWaiting = false;
                        hbAtDepart1 = hb;
                        Line(string.Format(CultureInfo.InvariantCulture,
                            "{0} [leg1 depart]: t={1:F1}s initCharge={2:F1}s initDrift={3:F2}m initMaxV={4:F1}km/h hbInit={5} hbDuring={6} hbDepart={7}",
                            name, leg1Elapsed, initChargeSec, maxInitDrift, maxInitSpeed * 3.6f, hbInitial, hbDuringInitCharge, hb));
                    }
                }
                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
                if (sawOffRoute1 && v < Engineer.StandingSpeed)
                    break;
            }
            // Cleanup must not turn a moving train into a passing stop.
            if (s.Engineer.Queue.Count > 0 && Mathf.Abs(loco.GetForwardSpeed()) >= 0.1f)
                Fail(name + " leg 1", $"still moving at {Mathf.Abs(loco.GetForwardSpeed()):F2} m/s before clearing orders");
            if (s.Engineer.Queue.Count > 0)
            {
                // Stopped past mark 1 (stopping accuracy is #135): hold where it stands without backing uphill.
                s.Engineer.ClearQueue();
                for (var settle = 0; settle < 20 && Mathf.Abs(loco.GetForwardSpeed()) >= Engineer.StandingSpeed; settle++)
                    yield return new WaitForSeconds(0.5f);
            }
            yield return new WaitForSeconds(1.5f);

            var midState = s.Read();
            var midFront = midState.LocoFront == ConsistEnd.A ? midState.EndA : midState.EndB;
            var midFrontOut = midState.LocoFront == ConsistEnd.A ? midState.OutwardA : midState.OutwardB;
            var overshoot1 = midFront.Track == mark1.Track
                ? (midFront.Offset - mark1.Offset) * (int)goalDir1
                : Vector3.Distance(Abs(loco), startPos1) - mark1Meters;
            var midGrade = midState.LocoFront == ConsistEnd.A ? midState.RiseTowardA : -midState.RiseTowardA;

            // A capacity refusal is distinct from a charging delay. It must
            // be supported by the force calculation, before departure.
            if (carsCount >= 20 && s.Engineer.Status == "Full braking cannot hold this descent")
            {
                var safe = !derailed && initWaiting && maxInitDrift < 1 && peakSpeed1 < 0.1
                    && throttleWithHb1 == 0 && movedWithHb1 == 0 && CountHandbrakes(cars) == carsCount
                    && startState.FullBrakeResistance > 0 && startState.GradePull > startState.FullBrakeResistance
                    && s.Engineer.Queue.Count == 0;
                Check(name + " capacity refusal", safe,
                    $"pull={startState.GradePull:F0} N, full braking plus rolling={startState.FullBrakeResistance:F0} N, secured={CountHandbrakes(cars)}, drift={maxInitDrift:F2} m, peak={peakSpeed1:F2} m/s");
                s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
                s.Stop(secure: true);
                yield return new WaitForSeconds(2f);
                yield return ClearSpawned(cars);
                yield break;
            }

            // 20-car case only: refusing to hold while charging after creeping 15 m with all hand brakes set
            // and holding the train stopped is an explicit pass.
            if (carsCount >= 20 && IsHoldChargeRefusal(s, loco, derailed))
            {
                var okRefuse1 = throttleWithHb1 == 0 && movedWithHb1 == 0;
                var detailRefuse1 = string.Format(CultureInfo.InvariantCulture,
                    "{0}: refused to hold on grade while charging (t={1:F1}s, initDrift={2:F2} m, thrWithHb={3}, movedWithHb={4}, grade={5:F2}%, status=\"{6}\", note=\"{7}\")",
                    slope.Name, leg1Elapsed, maxInitDrift, throttleWithHb1, movedWithHb1, midGrade * 100, s.Engineer.Status, s.LastNote ?? "");
                Check(name, okRefuse1, detailRefuse1);
                s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
                s.Stop(secure: true);
                yield return new WaitForSeconds(2f);
                yield return ClearSpawned(cars);
                yield break;
            }

            var leg1StoppedAfterRun = !derailed && !initWaiting && everFast1 && Mathf.Abs(loco.GetForwardSpeed()) < 0.3f;
            if (!leg1StoppedAfterRun)
            {
                var hbEnd1 = CountHandbrakes(cars);
                var rearAuxEnd1 = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
                var detail1 = string.Format(CultureInfo.InvariantCulture,
                    "{0}: leg 1 did not complete departure and stop (t={1:F1}s, initWaiting={2}, everFast1={3}, initDrift={4:F2} m, peak1={5:F1} km/h, overshoot1={6:F1} m [#135], grade={7:F2}%, hb={8}, rearAux={9:F2}, thrWithHb={10}, status=\"{11}\", derailed={12})",
                    slope.Name, leg1Elapsed, initWaiting, everFast1, maxInitDrift, peakSpeed1 * 3.6f, overshoot1, midGrade * 100, hbEnd1, rearAuxEnd1, throttleWithHb1, s.Engineer.Status, derailed);
                Fail(name, detail1);
                s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
                s.Stop(secure: true);
                yield return new WaitForSeconds(2f);
                yield return ClearSpawned(cars);
                yield break;
            }

            if (setOneHandbrakeAtMark1 && freightCars.Count > 0)
            {
                var targetCar = freightCars[freightCars.Count / 2];
                targetCar.brakeSystem?.SetHandbrakePosition(1f);
                yield return new WaitForSeconds(0.5f);
            }

            var stop1Pos = Abs(loco);
            var hbAtRestart = CountHandbrakes(cars);
            var rearAuxAtStop1 = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
            var engCylAtStop1 = BrakesMod.CylinderPressure(loco);
            Line(string.Format(CultureInfo.InvariantCulture,
                "{0} [at stop 1]: leg1={1:F1}s initDrift={2:F2}m peak1={3:F1} overshoot1={4:F1}m(#135) grade={5:F2}% hb={6} rearAux={7:F2} engCyl={8:F2}",
                name, leg1Elapsed, maxInitDrift, peakSpeed1 * 3.6f, overshoot1, midGrade * 100, hbAtRestart, rearAuxAtStop1, engCylAtStop1));

            // Restart mid-grade from wherever leg 1 stopped, targeting 400 m further downhill.
            var mark2 = TrackWalker.Advance(world.Network.Graph, midFront, midFrontOut, leg2Meters, world.SelectedBranchFunc, out var goalDir2);
            var wp2 = new Waypoint(mark2, WaypointAction.Stop) { Label = "downhill mark 2" };
            s.Engineer.Enqueue(wp2);

            var leg2Elapsed = 0f;
            var restartDownhill = midGrade < -0.004;
            var waiting = true;
            var waitSeconds = 0f;
            var maxWaitDrift = 0f;
            var maxWaitSpeed = 0f;
            var maxHbDuringRestart = hbAtRestart;
            var hbAtDepart2 = -1;
            var throttleWithHb2 = 0;
            var movedWithHb2 = 0;
            var everFast2 = false;
            var sawOffRoute2 = false;
            var peakSpeed2 = 0f;
            var traceTick = 0;
            var hbReleasedDuringRestart = false;
            while (leg2Elapsed < 480f && !derailed)
            {
                yield return new WaitForSeconds(0.5f);
                leg2Elapsed += 0.5f;
                traceTick++;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed2) peakSpeed2 = v;
                if (v > 2.0f) everFast2 = true;
                var drift = Vector3.Distance(Abs(loco), stop1Pos);
                var hb = CountHandbrakes(cars);
                if (hb > maxHbDuringRestart) maxHbDuringRestart = hb;
                var minAux = float.MaxValue;
                var maxCarCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                {
                    var a = BrakesMod.AuxiliaryPressure(freightCars[i]);
                    if (!float.IsNaN(a) && a < minAux) minAux = a;
                    maxCarCyl = Mathf.Max(maxCarCyl, BrakesMod.CylinderPressure(freightCars[i]));
                }
                var rearAux = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
                var rearCyl = rearCar != null ? BrakesMod.CylinderPressure(rearCar) : float.NaN;
                var locoPipe = loco.brakeSystem != null ? loco.brakeSystem.brakePipePressure : float.NaN;
                var rearPipe = rearCar?.brakeSystem != null ? rearCar.brakeSystem.brakePipePressure : float.NaN;
                var engCyl = BrakesMod.CylinderPressure(loco);
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                var indVal = ov?.IndependentBrake != null ? ov.IndependentBrake.Value : 0f;
                var status = s.Engineer.Status ?? "";
                var isAirWait = IsAirWaitStatus(status);
                if (hb > 0 && s.Controls.Throttle > 0.02f) throttleWithHb2++;
                if (hb > 0 && v > 0.50f) movedWithHb2++;
                if (status.StartsWith("Off the route", StringComparison.Ordinal) || status.StartsWith("Past the waypoint", StringComparison.Ordinal))
                    sawOffRoute2 = true;

                if (waiting)
                {
                    if (isAirWait || (restartDownhill && minAux < 4.6f && BrakesMod.Active) || hb > 0)
                    {
                        waitSeconds += 0.5f;
                        if (drift > maxWaitDrift) maxWaitDrift = drift;
                        if (v > maxWaitSpeed) maxWaitSpeed = v;
                    }
                    else
                    {
                        waiting = false;
                        hbAtDepart2 = hb;
                    }
                }
                if (hbAtRestart > 0 && hb == 0)
                    hbReleasedDuringRestart = true;

                var logLine = (waiting && (v > 0.15f || drift > 0.5f || traceTick % 4 == 0))
                    || (!waiting && traceTick % 6 == 0);
                if (logLine)
                {
                    if (traceTick % 20 == 0)
                        Line($"restart approach: left={s.Engineer.StopAt-s.Engineer.Progress:F1} target={s.Engineer.TargetSpeed:F2} grade={s.State.RiseTowardA:P2}");
                    Line(string.Format(CultureInfo.InvariantCulture,
                        "restart trace ({0}c{1}): t={2:F1}s v={3:F1} drift={4:F1}m {5} lever={6:F2} ind={7:F2} pipe={8:F2}(rear={9:F2}) aux={10:F2}(rear={11:F2}) carCyl={12:F2}(rear={13:F2}) engCyl={14:F2} hb={15} [{16}]",
                        carsCount, setOneHandbrakeAtMark1 ? "+hb" : "", leg2Elapsed, v * 3.6f, drift, DescentPower(loco, s),
                        autoVal, indVal, locoPipe, rearPipe, minAux < 100f ? minAux : float.NaN, rearAux,
                        maxCarCyl, rearCyl, engCyl, hb, status));
                }

                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
                if (sawOffRoute2 && v < Engineer.StandingSpeed)
                    break;
            }
            // Cleanup must not turn a moving train into a passing stop.
            if (s.Engineer.Queue.Count > 0 && Mathf.Abs(loco.GetForwardSpeed()) >= 0.1f)
                Fail(name + " leg 2", $"still moving at {Mathf.Abs(loco.GetForwardSpeed()):F2} m/s before clearing orders");
            if (s.Engineer.Queue.Count > 0)
            {
                s.Engineer.ClearQueue();
                for (var settle = 0; settle < 20 && Mathf.Abs(loco.GetForwardSpeed()) >= Engineer.StandingSpeed; settle++)
                    yield return new WaitForSeconds(0.5f);
            }
            yield return new WaitForSeconds(1.5f);

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot2 = endFront.Track == mark2.Track
                ? (endFront.Offset - mark2.Offset) * (int)goalDir2
                : Vector3.Distance(Abs(loco), stop1Pos) - leg2Meters;
            var endHb2 = CountHandbrakes(cars);
            var refusedHeld2 = carsCount >= 20 && IsHoldChargeRefusal(s, loco, derailed);
            var departedAndStopped2 = !waiting && everFast2 && Mathf.Abs(loco.GetForwardSpeed()) < 0.3f;

            Check(name + " stop 1", overshoot1 >= -15 && overshoot1 <= 6, $"first stop error {overshoot1:F1} m");
            if (!refusedHeld2)
                Check(name + " stop 2", overshoot2 >= -15 && overshoot2 <= 6, $"second stop error {overshoot2:F1} m");
            // Departure-only criteria (#131).
            var initHeld = maxInitDrift < maxAllowedDrift;
            var restartHeld = maxWaitDrift < maxAllowedDrift;
            var noThrottleWithHb = throttleWithHb1 == 0 && throttleWithHb2 == 0;
            var hbOffBeforeMove = movedWithHb1 == 0 && movedWithHb2 == 0
                && hbAtDepart1 == 0
                && (refusedHeld2 || (hbAtDepart2 == 0 && endHb2 == 0 && (!setOneHandbrakeAtMark1 || hbReleasedDuringRestart)));
            var speedControlled = peakSpeed1 * 3.6 <= 35.0 && peakSpeed2 * 3.6 <= 35.0;
            var ok = !derailed
                && initHeld
                && noThrottleWithHb
                && hbOffBeforeMove
                && speedControlled
                && (refusedHeld2 || (departedAndStopped2 && restartHeld));
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} (stop1 grade={1:F2}%): initDrift={2:F2} m, wait={3:F1}s, maxWaitDrift={4:F2} m, maxWaitSpeed={5:F1} km/h, hbInit={6}->{7}->{8}, hbRestart={9}->{10}->{11}, thrWithHb={12}/{13}, movedWithHb={14}/{15}, peak1={16:F1} km/h, peak2={17:F1} km/h (limit {18:F0}, cap 35), overshoot1={19:F1} m [#135], overshoot2={20:F1} m [#135], refused={21}, derailed={22}",
                slope.Name, midGrade * 100, maxInitDrift, waitSeconds, maxWaitDrift, maxWaitSpeed * 3.6f,
                hbInitial, hbDuringInitCharge, hbAtDepart1, hbAtRestart, maxHbDuringRestart, endHb2,
                throttleWithHb1, throttleWithHb2, movedWithHb1, movedWithHb2,
                peakSpeed1 * 3.6f, peakSpeed2 * 3.6f, limitKmh, overshoot1, overshoot2, refusedHeld2, derailed);
            Check(name, ok, detail);

            s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        /// <summary>
        /// Sets up a consist standing still on a downgrade with hand brakes OFF (hb=0), held purely by
        /// a full-service automatic application with auxiliary reservoirs drained to ~3.5 bar, then gives
        /// one downhill order. Verifies either that the engineer sets hand brakes before releasing air
        /// (0->N->0) on a steep grade, or holds on the independent alone (0->0->0) on a light cut/grade.
        /// Stopping accuracy is recorded for #135 and not judged here.
        /// </summary>
        private static IEnumerator RunDownhillPreparedRestartTest(World world, string name, Slope slope, int loadedHoppers, int emptyHoppers, double limitKmh, double runMeters, int expectedMinHb)
        {
            var expectHandbrakes = expectedMinHb > 0;
            if (slope == null)
            {
                Fail(name, "no suitable Climbs() grade");
                yield break;
            }
            var totalWagons = loadedHoppers + emptyHoppers;
            yield return BuildTrain(world, slope, new[] { "LocoS282A", "LocoS282B" }, hoppers: loadedHoppers, fromLowEnd: false, level: false, emptyHoppers: emptyHoppers, downhill: true);
            var cars = builtCars;
            if (cars == null || cars.Count < 2 + totalWagons)
            {
                Fail(name, $"couldn't spawn S282 + {totalWagons} cars on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            s.Stop(secure: false);
            var savedMaxSpeed = s.Engineer.Settings.MaxSpeed;
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var rearCar = freightCars.Count > 0 ? freightCars[freightCars.Count - 1] : null;
            var ov = loco.SimController?.controlsOverrider;

            // Step 1: charge reservoirs while spawn hand brakes hold the train.
            ov?.Brake?.Set(0f);
            ov?.IndependentBrake?.Set(1f);
            for (var t = 0f; t < 140f; t += 0.5f)
            {
                yield return new WaitForSeconds(0.5f);
                var minAux = float.MaxValue;
                var maxCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                {
                    var a = BrakesMod.AuxiliaryPressure(freightCars[i]);
                    if (!float.IsNaN(a) && a < minAux) minAux = a;
                    maxCyl = Mathf.Max(maxCyl, BrakesMod.CylinderPressure(freightCars[i]));
                }
                if (minAux >= 4.70f && maxCyl < 0.25f)
                    break;
            }

            // Step 2: apply full service (H-6 service notch 0.67, not emergency) until reservoirs equalize
            // around ~3.5 bar and car cylinders hold solidly, then lap both valves.
            ov?.Brake?.Set(0.67f);
            ov?.IndependentBrake?.Set(1f);
            for (var t = 0f; t < 45f; t += 0.5f)
            {
                yield return new WaitForSeconds(0.5f);
                var rearAuxCheck = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
                var minCylCheck = float.MaxValue;
                for (var i = 0; i < freightCars.Count; i++)
                    minCylCheck = Mathf.Min(minCylCheck, BrakesMod.CylinderPressure(freightCars[i]));
                if (t >= 12f && !float.IsNaN(rearAuxCheck) && rearAuxCheck <= 3.70f && minCylCheck >= 2.8f)
                    break;
            }
            ov?.Brake?.Set(0.33f);
            ov?.IndependentBrake?.Set(0.50f);
            yield return new WaitForSeconds(1.0f);

            // Step 3: release all hand brakes and verify the train stands still with hb=0 on automatic air.
            foreach (var c in cars)
                c.brakeSystem?.SetHandbrakePosition(0f);
            var setupPos = Abs(loco);
            var setupDrift = 0f;
            var setupMaxV = 0f;
            for (var i = 0; i < 6; i++)
            {
                yield return new WaitForSeconds(0.5f);
                setupDrift = Mathf.Max(setupDrift, Vector3.Distance(Abs(loco), setupPos));
                setupMaxV = Mathf.Max(setupMaxV, Mathf.Abs(loco.GetForwardSpeed()));
            }

            var setupState = s.Read();
            var setupGrade = setupState.LocoFront == ConsistEnd.A ? setupState.RiseTowardA : -setupState.RiseTowardA;
            var setupDownhill = setupGrade < -0.004;
            var setupHb = CountHandbrakes(cars);
            var setupRearAux = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
            var setupMinCarCyl = float.MaxValue;
            for (var i = 0; i < freightCars.Count; i++)
                setupMinCarCyl = Mathf.Min(setupMinCarCyl, BrakesMod.CylinderPressure(freightCars[i]));
            var setupEngCyl = BrakesMod.CylinderPressure(loco);
            Line(string.Format(CultureInfo.InvariantCulture,
                "{0} [setup ready]: grade={1:F2}% hb={2} v={3:F1}km/h drift={4:F2}m rearAux={5:F2} minCarCyl={6:F2} engCyl={7:F2} lever={8:F2}",
                name, setupGrade * 100, setupHb, setupMaxV * 3.6f, setupDrift, setupRearAux, setupMinCarCyl, setupEngCyl, ov?.Brake?.Value ?? 0f));

            var startPos = Abs(loco);
            var frontPos = setupState.LocoFront == ConsistEnd.A ? setupState.EndA : setupState.EndB;
            var frontOut = setupState.LocoFront == ConsistEnd.A ? setupState.OutwardA : setupState.OutwardB;
            var mark = TrackWalker.Advance(world.Network.Graph, frontPos, frontOut, runMeters, world.SelectedBranchFunc, out var goalDir);

            // Step 4: give one downhill order; engineer takes over from standing still with hb=0.
            var hbAtOrder = CountHandbrakes(cars);
            s.Engineer.Settings.MaxSpeed = limitKmh / 3.6;
            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(mark, WaypointAction.Stop) { Label = "prepared restart mark" });

            var derailed = false;
            var elapsed = 0f;
            var waiting = true;
            var waitSeconds = 0f;
            var maxWaitDrift = 0f;
            var maxWaitSpeed = 0f;
            var maxHbDuringWait = hbAtOrder;
            var sawSetHb = false;
            var releasedAirBeforeHb = 0;
            var hbAtDepart = -1;
            var throttleWithHb = 0;
            var movedWithHb = 0;
            var everFast = false;
            var sawOffRoute = false;
            var peakSpeed = 0f;
            var traceTick = 0;
            while (elapsed < 480f && !derailed)
            {
                var step = elapsed < 3.0f ? 0.1f : 0.5f;
                yield return new WaitForSeconds(step);
                elapsed += step;
                traceTick++;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                if (v > peakSpeed) peakSpeed = v;
                if (v > 2.0f) everFast = true;
                var drift = Vector3.Distance(Abs(loco), startPos);
                var hb = CountHandbrakes(cars);
                if (hb > maxHbDuringWait) maxHbDuringWait = hb;
                if (hb > 0) sawSetHb = true;
                var autoVal = ov?.Brake != null ? ov.Brake.Value : 0f;
                var indVal = ov?.IndependentBrake != null ? ov.IndependentBrake.Value : 0f;
                if (expectHandbrakes && !sawSetHb && hb == 0 && autoVal < 0.25f)
                    releasedAirBeforeHb++;
                var minAux = float.MaxValue;
                var maxCarCyl = 0f;
                for (var i = 0; i < freightCars.Count; i++)
                {
                    var a = BrakesMod.AuxiliaryPressure(freightCars[i]);
                    if (!float.IsNaN(a) && a < minAux) minAux = a;
                    maxCarCyl = Mathf.Max(maxCarCyl, BrakesMod.CylinderPressure(freightCars[i]));
                }
                var rearAux = rearCar != null ? BrakesMod.AuxiliaryPressure(rearCar) : float.NaN;
                var locoPipe = loco.brakeSystem != null ? loco.brakeSystem.brakePipePressure : float.NaN;
                var rearPipe = rearCar?.brakeSystem != null ? rearCar.brakeSystem.brakePipePressure : float.NaN;
                var engCyl = BrakesMod.CylinderPressure(loco);
                var status = s.Engineer.Status ?? "";
                var isAirWait = IsAirWaitStatus(status);
                if (hb > 0 && s.Controls.Throttle > 0.02f) throttleWithHb++;
                if (hb > 0 && v > 0.50f) movedWithHb++;
                if (status.StartsWith("Off the route", StringComparison.Ordinal) || status.StartsWith("Past the waypoint", StringComparison.Ordinal))
                    sawOffRoute = true;

                if (waiting)
                {
                    if (isAirWait || (setupDownhill && minAux < 4.6f && BrakesMod.Active) || hb > 0)
                    {
                        waitSeconds += step;
                        if (drift > maxWaitDrift) maxWaitDrift = drift;
                        if (v > maxWaitSpeed) maxWaitSpeed = v;
                    }
                    else
                    {
                        waiting = false;
                        hbAtDepart = hb;
                    }
                }

                var logLine = elapsed <= 3.1f
                    || (waiting && (v > 0.15f || drift > 0.5f || traceTick % 4 == 0))
                    || (!waiting && traceTick % 6 == 0);
                if (logLine)
                {
                    Line(string.Format(CultureInfo.InvariantCulture,
                        "prepared trace ({0}): t={1:F1}s v={2:F1} drift={3:F2}m thr={4:F2} lever={5:F2} ind={6:F2} pipe={7:F2}(rear={8:F2}) aux={9:F2}(rear={10:F2}) carCyl={11:F2} engCyl={12:F2} hb={13} [{14}]",
                        expectedMinHb >= 8 ? "steep-10c" : expectedMinHb > 0 ? "steep-2c" : "ind-2c", elapsed, v * 3.6f, drift, s.Controls.Throttle,
                        autoVal, indVal, locoPipe, rearPipe, minAux < 100f ? minAux : float.NaN, rearAux,
                        maxCarCyl, engCyl, hb, status));
                }

                foreach (var c in cars)
                    if (c == null || c.derailed) derailed = true;
                if (derailed) break;
                if (s.Engineer.Queue.Count == 0 && v < 0.1f) break;
                if ((sawOffRoute && v < 0.20f) || (!waiting && everFast && v < 0.10f))
                    break;
            }
            if (s.Engineer.Queue.Count > 0)
            {
                s.Engineer.ClearQueue();
                for (var settle = 0; settle < 20 && Mathf.Abs(loco.GetForwardSpeed()) >= Engineer.StandingSpeed; settle++)
                    yield return new WaitForSeconds(0.5f);
            }
            yield return new WaitForSeconds(1.5f);

            var endState = s.Read();
            var endFront = endState.LocoFront == ConsistEnd.A ? endState.EndA : endState.EndB;
            var overshoot = endFront.Track == mark.Track
                ? (endFront.Offset - mark.Offset) * (int)goalDir
                : Vector3.Distance(Abs(loco), startPos) - runMeters;
            var endHb = CountHandbrakes(cars);
            var departedAndStopped = !derailed && !waiting && everFast && Mathf.Abs(loco.GetForwardSpeed()) < 0.3f;

            var setupOk = setupHb == 0
                && setupMaxV < 0.1f
                && setupDrift < 0.2f
                && !float.IsNaN(setupRearAux) && setupRearAux <= 3.85f
                && setupMinCarCyl >= 2.5f
                && (expectHandbrakes ? setupGrade <= -0.020 : (setupGrade <= -0.005 && setupGrade >= -0.015));
            var hbOk = expectHandbrakes
                ? (hbAtOrder == 0 && maxHbDuringWait >= expectedMinHb && releasedAirBeforeHb == 0 && hbAtDepart == 0 && endHb == 0)
                : (hbAtOrder == 0 && maxHbDuringWait == 0 && waitSeconds >= 5.0f && hbAtDepart == 0 && endHb == 0);
            var ok = setupOk
                && hbOk
                && departedAndStopped
                && maxWaitDrift < 1.0f
                && throttleWithHb == 0
                && movedWithHb == 0
                && peakSpeed * 3.6 <= 35.0;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0} (setup grade={1:F2}%, hb={2}, v={3:F1}, rearAux={4:F2}): hb={5}->{6}->{7} (end={8}, airBeforeHb={9}), wait={10:F1}s, maxWaitDrift={11:F2} m, maxWaitSpeed={12:F1} km/h, thrWithHb={13}, movedWithHb={14}, peak={15:F1} km/h (limit {16:F0}, cap 35), overshoot={17:F1} m [#135], derailed={18}",
                slope.Name, setupGrade * 100, setupHb, setupMaxV * 3.6f, setupRearAux,
                hbAtOrder, maxHbDuringWait, hbAtDepart, endHb, releasedAirBeforeHb,
                waitSeconds, maxWaitDrift, maxWaitSpeed * 3.6f, throttleWithHb, movedWithHb,
                peakSpeed * 3.6f, limitKmh, overshoot, derailed);
            Check(name, ok, detail);

            s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }

        private static IEnumerator RunDownhillShutCockTest(World world, string name, Slope slope, int carsCount, double limitKmh)
        {
            if (slope == null)
            {
                Fail(name, "no suitable Climbs() grade");
                yield break;
            }
            yield return BuildTrain(world, slope, new[] { "LocoS282A", "LocoS282B" }, hoppers: carsCount, fromLowEnd: false, level: false, downhill: true);
            var cars = builtCars;
            if (cars == null || cars.Count < 2 + carsCount)
            {
                Fail(name, $"couldn't spawn S282 + {carsCount} cars on {slope.Name}");
                yield break;
            }
            var loco = cars.FirstOrDefault(c => c != null && c.IsLoco);
            if (loco == null)
            {
                Fail(name, "no loco in spawned consist");
                yield return ClearSpawned(cars);
                yield break;
            }
            var s = Host.SessionFor(loco, true);
            var savedMaxSpeed = s.Engineer.Settings.MaxSpeed;
            for (var w = 0; w < 25 && s.Steam != null && s.Steam.Pressure < 7f; w++)
                yield return new WaitForSeconds(1f);

            // Shut the angle cock midway down the train (behind the 5th freight car) so the rear cars
            // are cut in (not isolated at their distributor) yet cannot charge from the brake pipe.
            var freightCars = cars.Where(c => !Session.IsPower(c)).ToList();
            var midCar = freightCars[freightCars.Count / 2];
            var nextCar = freightCars[freightCars.Count / 2 + 1];
            var closedCocks = 0;
            foreach (var c in new[] { midCar.frontCoupler, midCar.rearCoupler })
            {
                if (c != null && c.IsCoupled() && c.coupledTo.train == nextCar)
                {
                    c.IsCockOpen = false;
                    c.coupledTo.IsCockOpen = false;
                    closedCocks += 2;
                }
            }
            var rearCar = freightCars[freightCars.Count - 1];
            var startPos = Abs(loco);
            var startState = s.Read();
            var frontPos = startState.LocoFront == ConsistEnd.A ? startState.EndA : startState.EndB;
            var frontOut = startState.LocoFront == ConsistEnd.A ? startState.OutwardA : startState.OutwardB;
            var goalPos = TrackWalker.Advance(world.Network.Graph, frontPos, frontOut, 400.0, world.SelectedBranchFunc, out _);

            s.Engineer.Settings.MaxSpeed = limitKmh / 3.6;
            s.Engineer.SetWaypoints();
            s.Engineer.Enqueue(new Waypoint(goalPos, WaypointAction.Stop) { Label = "shut-cock mark" });

            var maxDrift = 0f;
            var maxSpeed = 0f;
            var elapsed = 0f;
            var noteAt = -1f;
            var throttleWithHb = 0;
            while (elapsed < 150f)
            {
                yield return new WaitForSeconds(5f);
                elapsed += 5f;
                var v = Mathf.Abs(loco.GetForwardSpeed());
                var drift = Vector3.Distance(Abs(loco), startPos);
                if (v > maxSpeed) maxSpeed = v;
                if (drift > maxDrift) maxDrift = drift;
                if (noteAt < 0 && !string.IsNullOrEmpty(s.LastNote))
                    noteAt = elapsed;
                var locoPipe = loco.brakeSystem != null ? loco.brakeSystem.brakePipePressure : float.NaN;
                var rearPipe = rearCar.brakeSystem != null ? rearCar.brakeSystem.brakePipePressure : float.NaN;
                var frontAux = BrakesMod.AuxiliaryPressure(freightCars[0]);
                var rearAux = BrakesMod.AuxiliaryPressure(rearCar);
                var hb = CountHandbrakes(cars);
                if (hb > 0 && s.Controls.Throttle > 0.02f) throttleWithHb++;
                Line(string.Format(CultureInfo.InvariantCulture,
                    "shut-cock trace: t={0:F0}s v={1:F1} drift={2:F2}m pipe={3:F2}(rear={4:F2}) auxFront={5:F2} auxRear={6:F2} hb={7} [{8}]",
                    elapsed, v * 3.6f, drift, locoPipe, rearPipe, frontAux, rearAux, hb, s.Engineer.Status));
            }

            var endRearAux = BrakesMod.AuxiliaryPressure(rearCar);
            var endFrontAux = BrakesMod.AuxiliaryPressure(freightCars[0]);
            var endHb = CountHandbrakes(cars);
            // With a shut angle cock, rear car never charges: train must stay held (< 1 m drift, handbrakes on,
            // no throttle taken) and raise a note within a couple of minutes.
            var ok = closedCocks == 2 && maxDrift < 1.0f && endHb > 0 && throttleWithHb == 0 && endRearAux < 0.5f && !string.IsNullOrEmpty(s.LastNote) && noteAt <= 135f;
            var detail = string.Format(CultureInfo.InvariantCulture,
                "{0}: closedCocks={1}, after 150s auxFront={2:F2} bar, auxRear={3:F2} bar, maxDrift={4:F2} m, maxSpeed={5:F1} km/h, hb={6}, thrWithHb={7}, noteAt={8:F0}s, status=\"{9}\", note=\"{10}\"",
                slope.Name, closedCocks, endFrontAux, endRearAux, maxDrift, maxSpeed * 3.6f, endHb, throttleWithHb, noteAt, s.Engineer.Status, s.LastNote ?? "");
            Check(name, ok, detail);

            s.Engineer.Settings.MaxSpeed = savedMaxSpeed;
            s.Stop(secure: true);
            yield return new WaitForSeconds(2f);
            yield return ClearSpawned(cars);
        }
    }
}
