#if !PUBLIC_RELEASE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Tracks;
using AIEngineer.Game;
using DV.Common;
using DV.ThingTypes;
using DV.ThingTypes.TransitionHelpers;
using DV.Utils;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    /// <summary>
    /// Assignments through a real save, quit and load (scripts/run_selftest.py --reload): "savework" gives
    /// orders and saves by the game's own save, the game quits and starts again, and "loadwork" resumes them.
    /// </summary>
    internal static partial class SelfTest
    {
        private static string SavedNotes => Path.Combine(FolderPath, "selftest-saved.txt");

        private static IEnumerator SaveWorkPart()
        {
            var world = Host.World;
            world.ScanCars();
            var level = LevelTracks(world).FirstOrDefault(s => !world.Occupancy.IsOccupied(s.Track, int.MinValue));
            if (level == null)
            {
                Fail("save work", "no free level track");
                yield break;
            }
            var mid = level.Length / 2;
            var point = world.Network.WorldPointAt(new TrackPosition(level.Track, mid));
            PlayerManager.TeleportPlayer(point + Vector3.right * 12 + Vector3.up * 3, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSecondsRealtime(10);
            var rail = world.Network.Tracks[level.Track];
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var train = SpawnTestTrain(new List<TrainCarLivery> { Livery("LocoDE2"), flat, flat, flat }, rail, mid - 160, false);
            var cut = SpawnTestTrain(new List<TrainCarLivery> { flat, flat }, rail, mid + 20, false);
            var light = SpawnTestTrain(new List<TrainCarLivery> { Livery("LocoDE2") }, rail, mid + 120, false);
            if (train?.Count != 4 || cut?.Count != 2 || light?.Count != 1)
            {
                Fail("save work", $"couldn't spawn the trains on {level.Name}: {train?.Count}, {cut?.Count}, {light?.Count}");
                yield break;
            }
            yield return new WaitForSeconds(4);
            DV.Simulation.Controllers.StartupHelper.Startup(train[0]);
            DV.Simulation.Controllers.StartupHelper.Startup(light[0]);
            yield return new WaitForSeconds(5);
            world.ScanCars();

            // A named end of the cut, the one toward the train, so a list turned round on loading matters.
            var set = cut[0].trainset;
            var ends = new[] { set.GetEndmost(true), set.GetEndmost(false) };
            var near = Vector3.Distance(ends[0].transform.position, train[0].transform.position)
                < Vector3.Distance(ends[1].transform.position, train[0].transform.position) ? 0 : 1;
            var stands = Dispatch.Cuts(world, Dispatch.MapPosition(cut[0]), 60, null).Find(c => c.Set == set);
            var picker = Host.SessionFor(train[0], true);
            picker.GiveOrder(OrderWait.Player().Order(), false);
            picker.GiveOrder(OrderGoals.PickUp(world.Graph, stands.Ends, set.id, near, stands.EndNames, world.SelectedBranchFunc,
                Arrival.Any, "saved cut"), true);
            var mover = Host.SessionFor(light[0], true);
            mover.GiveOrder(OrderWait.Duration(20).Order(), false);
            var goal = new TrackPosition(level.Track, Math.Min(level.Length - 30, mid + 220));
            mover.GiveOrder(new Waypoint(goal) { Label = "saved stop" }, true);
            var held = mover.Pause();
            yield return new WaitForSeconds(3);
            foreach (var loco in new[] { train[0], light[0] })
                loco.brakeSystem.SetHandbrakePosition(1f);
            Check("save work: orders", held == null && mover.Paused && mover.Engineer.Queue.Count == 2 && picker.Engineer.Queue.Count == 2,
                $"{held ?? "held"}, {picker.Engineer.Queue.Count} and {mover.Engineer.Queue.Count} orders");
            File.WriteAllLines(SavedNotes, new[] { train[0].CarGUID, light[0].CarGUID, ends[near].train.CarGUID,
                string.Join(",", train[0].trainset.cars.Select(c => c.CarGUID)), string.Join(",", set.cars.Select(c => c.CarGUID)),
                goal.Track.ToString(), goal.Offset.ToString("R", System.Globalization.CultureInfo.InvariantCulture) });
            var saved = SingletonBehaviour<SaveGameManager>.Instance.Save(SaveType.Manual);
            yield return new WaitForSecondsRealtime(8);
            Check("save work: saved", saved != null, saved == null ? "the game refused to save" : "by the game's own save");
        }

        private static IEnumerator LoadWorkPart()
        {
            var notes = File.Exists(SavedNotes) ? File.ReadAllLines(SavedNotes) : new string[0];
            if (notes.Length < 7)
            {
                Fail("load work", "no notes from the run that saved");
                yield break;
            }
            TrainCar Car(string id) => CarSpawner.Instance.AllCars.SingleOrDefault(c => c != null && c.logicCar != null && c.CarGUID == id);
            string Way(string was, Trainset now)
            {
                var ids = now.cars.Select(c => c.CarGUID).ToArray();
                return ids.SequenceEqual(was.Split(',')) ? "as saved" : ids.Reverse().SequenceEqual(was.Split(',')) ? "reversed" : "changed";
            }
            var loco = Car(notes[0]);
            var light = Car(notes[1]);
            var joint = Car(notes[2]);
            if (loco == null || light == null || joint == null)
            {
                Fail("load work", $"a saved car is gone: loco {loco != null}, light engine {light != null}, cut {joint != null}");
                yield break;
            }
            Line($"loaded: the train is listed {Way(notes[3], loco.trainset)}, the cut {Way(notes[4], joint.trainset)}");
            var picks = AssignmentSaves.Pending.FirstOrDefault(d => d.Loco == notes[0]);
            var moves = AssignmentSaves.Pending.FirstOrDefault(d => d.Loco == notes[1]);
            Check("load work: drafts", picks != null && moves != null && picks.Blocked == null && moves.Blocked == null && !picks.Held && moves.Held,
                string.Join("; ", AssignmentSaves.Pending.Select(d => $"{d.Name}: {d.Summary}, held {d.Held}")));
            Check("load work: nothing sets off", Host.SessionFor(loco, false)?.Engineer.Mode != EngineerMode.Waypoints
                && Host.SessionFor(light, false)?.Engineer.Mode != EngineerMode.Waypoints, "drafts wait for the player");
            if (picks == null || moves == null)
                yield break;
            var resumedPick = AssignmentSaves.Resume(picks);
            var resumedMove = AssignmentSaves.Resume(moves);
            Check("load work: resume", resumedPick && resumedMove, $"{picks.Problem ?? "pickup resumed"}; {moves.Problem ?? "stop resumed"}");
            var picker = Host.SessionFor(loco, true);
            var mover = Host.SessionFor(light, true);
            if (resumedPick)
            {
                yield return new WaitForSeconds(5);
                Check("load work: wait kept", picker.Engineer.Queue.Count == 2 && picker.Engineer.AwaitsRelease && loco.GetAbsSpeed() < 0.1f,
                    $"{picker.Engineer.Queue.Count} orders, {picker.Engineer.Status}");
                picker.Engineer.Queue[0].WaitCondition?.Release();
                Host.Wake(picker);
            }
            for (var i = 0; i < 240 && ((resumedPick && picker.Engineer.Queue.Count > 0) || (resumedMove && mover.Engineer.Queue.Count > 0)); i++)
                yield return new WaitForSeconds(1);
            if (resumedPick)
            {
                var met = new[] { joint.frontCoupler, joint.rearCoupler }.Any(c => c.coupledTo != null && notes[3].Split(',').Contains(c.coupledTo.train.CarGUID));
                Check("load work: pickup", loco.trainset == joint.trainset && loco.trainset.cars.Count == 6 && met,
                    $"{loco.trainset.cars.Count} cars, coupled at the end asked for {met}, {picker.Engineer.Status}");
            }
            if (resumedMove)
            {
                var goal = Host.World.Network.WorldPointAt(new TrackPosition(int.Parse(notes[5]),
                    double.Parse(notes[6], System.Globalization.CultureInfo.InvariantCulture)));
                var away = Math.Min(Vector3.Distance(light.frontCoupler.transform.position, goal), Vector3.Distance(light.rearCoupler.transform.position, goal));
                Check("load work: stop", mover.Engineer.Queue.Count == 0 && away < 6, $"{away:F1} m from the saved stop, {mover.Engineer.Status}");
            }
        }
    }
}
#endif
