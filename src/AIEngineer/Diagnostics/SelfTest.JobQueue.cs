using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Game;
using AIEngineer.UI.Tablet;
using DV.Logic.Job;
using DV.ThingTypes;
using DV.ThingTypes.TransitionHelpers;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    internal static partial class SelfTest
    {
        private static IEnumerator PreviewJobs(Session crew, World world, Job job)
        {
            var before = crew.Engineer.Queue.ToArray();
            var run = crew.Jobs;
            var camera = PlayerManager.ActiveCamera;
            var page = TabletUi.Page;
            var tablet = UnityEngine.Object.Instantiate(Held.EngineerTablet.Template,
                camera.transform.position + camera.transform.forward * 0.42f,
                Quaternion.LookRotation(camera.transform.forward, camera.transform.up));
            try
            {
                yield return HoldUp(tablet, camera);
                TabletUi.Page = TabletTab.Jobs;
                var screen = tablet.GetComponent<Held.EngineerTabletScreen>();
                yield return new WaitForSeconds(2);
                screen.DrawNow();
                var index = Jobs.Taken().IndexOf(job);
                var picked = index >= 0 && screen.PressSlotForTest(screen.SlotAt(new Vector2(110, 194 + 78 * index)));
                yield return new WaitForSeconds(0.6f);
                screen.DrawNow();
                SaveScreen(screen, "tablet-job-guide");
                var opened = picked && screen.PressSlotForTest(screen.SlotAt(new Vector2(420, 804)));
                yield return new WaitForSeconds(0.6f);
                screen.DrawNow();
                var selection = new[] { Jobs.Read(world, job) };
                var plan = JobPreview.Get(world, crew.Loco, selection);
                for (var n = 0; n < 60 && plan.Computing; n++)
                {
                    yield return new WaitForSecondsRealtime(0.1f);
                    plan = JobPreview.Get(world, crew.Loco, selection);
                }
                SaveScreen(screen, "tablet-job-preview");
                var valid = opened && TabletPages.PreviewVisible && crew.Jobs == run && before.SequenceEqual(crew.Engineer.Queue);
                Check("jobs preview", valid && !plan.Computing && plan.Accepted == 1
                    && plan.Lines.Any(line => line.Contains("First approach")), string.Join(" / ", plan.Lines));
                screen.PressSlotForTest(screen.SlotAt(new Vector2(90, 110)));
                yield return new WaitForSeconds(0.6f);
                screen.DrawNow();
                if (picked)
                    screen.PressSlotForTest(screen.SlotAt(new Vector2(110, 194 + 78 * index)));
            }
            finally
            {
                TabletPages.ClosePreview();
                TabletUi.Page = page;
                UnityEngine.Object.Destroy(tablet);
            }
        }

        private static IEnumerator QueuedJob(Session s, World world, StationController station, NamedTrack from1, NamedTrack to1, NamedTrack from2, NamedTrack to2)
        {
            const string kept = "jobs D: a job added to the queue keeps the one being worked";
            const string worked = "jobs D: both worked, the first one first";
            var flat = TrainCarType.FlatbedEmpty.ToV2();
            var car1 = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { flat }, new List<bool> { false }, world.Network.Tracks[from1.Track], true, true);
            var car2 = CarSpawner.Instance.SpawnCarTypesOnTrack(new List<TrainCarLivery> { flat }, new List<bool> { false }, world.Network.Tracks[from2.Track], true, true);
            if (car1 == null || car1.Count < 1 || car2 == null || car2.Count < 1)
            {
                Fail(kept, $"couldn't spawn the flatcars on {from1.Id} and {from2.Id}");
                yield break;
            }
            yield return new WaitForSeconds(5);
            world.ScanCars();
            Job job1, job2;
            try
            {
                job1 = MakeHaul(world, station, car1, from1, to1);
                job2 = MakeHaul(world, station, car2, from2, to2);
            }
            catch (System.Exception e)
            {
                Fail(kept, $"couldn't make the jobs: {e.GetType().Name}: {e.Message}");
                yield break;
            }
            Line($"jobs D: {job1.ID} takes {car1[0].ID} from {from1.Id} to {to1.Id}; {job2.ID}, added to the queue, {car2[0].ID} from {from2.Id} to {to2.Id}");
            var guide = only != null && only.Contains("jobguide");
            if (guide)
            {
                s.Stop(true);
                ConductorDesk.LocoForTest = s.Loco;
                try
                {
                    var why = ConductorDesk.PlanJob(world, job1.ID, 0);
                    Check("job guide: preview the correct pickup without lining switches",
                        why == null && s.Conductor.Destination?.PickupOwner == car1[0].trainset.id
                        && s.Conductor.SwitchesThrown == 0, why ?? s.Conductor.Destination?.Label);
                }
                finally
                {
                    ConductorDesk.LocoForTest = null;
                    ConductorDesk.StandDown();
                }
            }
            var chosen = TabletUi.Chosen;
            TabletUi.Chosen = s.Loco;
            if (only != null && only.Contains("preview"))
            {
                yield return PreviewJobs(s, world, job1);
                if (!Part("jobqueue") && !Part("jobs"))
                {
                    TabletUi.Chosen = chosen;
                    yield return ClearCars(s, car1.Concat(car2));
                    yield break;
                }
            }
            TabletMap.WorkJobs(world, new List<Job> { job1 }, queue: false);
            var first = s.Jobs;
            yield return new WaitForSeconds(20);
            TabletMap.WorkJobs(world, new List<Job> { job2 }, queue: true);
            var same = first != null && s.Jobs == first;
            Check(kept, same && first.ThenIds == job2.ID,
                $"run kept {same}; working '{s.Jobs?.Ids}', then '{s.Jobs?.ThenIds}'; status '{s.Engineer.Status}'");
            Check("jobs D: dispatch shows active and queued crews",
                Main.JobCrew(job1.ID)?.StartsWith(s.Name) == true && Main.JobCrew(job2.ID) == s.Name + " · Queued",
                $"{Main.JobCrew(job1.ID)} / {Main.JobCrew(job2.ID)}");
            if (guide || (only != null && only.Contains("jobcrew")))
            {
                TabletUi.Chosen = chosen;
                s.Stop(true);
                Check("jobs D: handback clears both assignments",
                    Main.JobCrew(job1.ID) == null && Main.JobCrew(job2.ID) == null, s.Name);
                yield return ClearCars(s, car1.Concat(car2));
                yield break;
            }
            // Simulate a replacement whose cars disappeared between selection and handoff.
            var orders = s.Engineer.Queue.ToArray();
            var blocked = new JobView { Job = job2, Id = job2.ID, Blocked = "a car of it isn't on the map" };
            var accepted = TabletMap.WorkJobViews(world, new List<JobView> { blocked }, add: false);
            var stale = new List<JobView> { new JobView { Id = "missing" } };
            var appended = TabletMap.WorkJobViews(world, stale, add: true);
            var replaced = TabletMap.WorkJobViews(world, stale, add: false);
            TabletUi.Chosen = chosen;
            Check("jobs D: missing jobs cannot append or replace",
                !appended && !replaced && same && s.Jobs == first && first.ThenIds == job2.ID && orders.SequenceEqual(s.Engineer.Queue),
                $"appended {appended}; replaced {replaced}; working '{s.Jobs?.Ids}', then '{s.Jobs?.ThenIds}'");
            Check("jobs D: a rejected replacement keeps the run, its orders and the next job",
                !accepted && same && s.Jobs == first && first.ThenIds == job2.ID && orders.SequenceEqual(s.Engineer.Queue),
                $"accepted {accepted}; working '{s.Jobs?.Ids}', then '{s.Jobs?.ThenIds}'; orders {orders.Length} -> {s.Engineer.Queue.Count}");
            var elapsed = 0f;
            var firstDoneAt = -1f;
            var secondStartedAt = -1f;
            var secondDoneAt = -1f;
            while (elapsed < 2400 && s.Jobs != null)
            {
                yield return new WaitForSeconds(1);
                elapsed += 1;
                if (firstDoneAt < 0 && job1.tasks.TrueForAll(t => t.state == TaskState.Done))
                    firstDoneAt = elapsed;
                if (secondDoneAt < 0 && job2.tasks.TrueForAll(t => t.state == TaskState.Done))
                    secondDoneAt = elapsed;
                if (secondStartedAt < 0 && s.Jobs != null && s.Jobs != first)
                    secondStartedAt = elapsed;
                if ((int)elapsed % 15 == 0)
                    Trace(s, "jobs D", elapsed);
            }
            // Done once is done: with Persistent Jobs a delivered car not yet turned in may be
            // suspended, and a job made here then reads it as gone.
            var done1 = firstDoneAt >= 0 || job1.tasks.TrueForAll(t => t.state == TaskState.Done);
            var done2 = secondDoneAt >= 0 || job2.tasks.TrueForAll(t => t.state == TaskState.Done);
            Check(worked, done1 && done2 && firstDoneAt >= 0 && secondStartedAt >= firstDoneAt,
                $"{job1.ID} {(done1 ? "done" : "NOT done: " + Jobs.Read(world, job1).Summary)} at {firstDoneAt:F0} s, {job2.ID} {(done2 ? "done" : "NOT done: " + Jobs.Read(world, job2).Summary)}, its run began at {secondStartedAt:F0} s; " +
                $"{(s.Jobs == null ? "finished" : "still going: " + s.Jobs.Status)} after {elapsed:F0} s; status '{s.Engineer.Status}'");
            yield return ClearCars(s, car1.Concat(car2));
        }
    }
}
