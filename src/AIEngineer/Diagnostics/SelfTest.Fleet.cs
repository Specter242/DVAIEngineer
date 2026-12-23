using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using AIEngineer.UI.Tablet;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AIEngineer.Diagnostics
{
    internal static partial class SelfTest
    {
        // Use the same 20 stationary engines throughout. Road at zero exercises
        // the active controller, track walk and scans without changing the scene.
        private static IEnumerator FleetBenchmark(List<Session> crews)
        {
            var world = Host.World;
            world.ScanCars();
            var camera = PlayerManager.ActiveCamera;
            var template = Held.EngineerTablet.Template;
            if (camera == null || template == null || world.Occupancy.ScanIncomplete)
            {
                Fail("fleetbench setup", "need a camera, standalone tablet and complete occupancy");
                yield break;
            }
            var previous = TabletUi.Chosen;
            var page = TabletUi.Page;
            var tablet = UnityEngine.Object.Instantiate(template, camera.transform.position + camera.transform.forward * 0.42f,
                Quaternion.LookRotation(camera.transform.forward, camera.transform.up));
            try
            {
                yield return HoldUp(tablet, camera);
                var screen = tablet.GetComponent<Held.EngineerTabletScreen>();
                TabletUi.Chosen = crews[0].Loco;
                TabletUi.Page = TabletTab.Engineers;
                var allocated = AllocationCounter();
                foreach (var crew in crews)
                {
                    crew.Engineer.SetWaypoints();
                    Host.Wake(crew);
                }
                Line($"fleetbench: tick rate {Main.Settings.TickRate}, 20 DE2s, Road target 0, others idle");
                foreach (var count in new[] { 0, 1, 5, 10, 20 })
                {
                    for (var i = 0; i < count; i++)
                        crews[i].SetRoad(true, 0);
                    foreach (var open in new[] { false, true })
                    {
                        tablet.SetActive(open);
                        if (open)
                            yield return HoldUp(tablet, camera);
                        yield return new WaitForSecondsRealtime(4);
                        yield return FleetSample(crews, count, screen, open, allocated);
                        if (open && count == 10)
                        {
                            screen.DrawNow();
                            var opened = screen.PressSlotForTest(screen.SlotAt(new Vector2(840, 882)));
                            yield return new WaitForSecondsRealtime(0.6f);
                            SaveScreen(screen, "fleet-mixed");
                            var filtered = screen.PressSlotForTest(screen.SlotAt(new Vector2(230, 116)));
                            yield return new WaitForSecondsRealtime(0.6f);
                            SaveScreen(screen, "fleet-running");
                            var paged = screen.PressSlotForTest(screen.SlotAt(new Vector2(987, 804)));
                            yield return new WaitForSecondsRealtime(0.6f);
                            SaveScreen(screen, "fleet-second");
                            Check("fleetbench roster", opened && filtered && paged && TabletFleet.Visible
                                && TabletFleet.FirstRow == 6, $"open {opened}, running {filtered}, second page {paged}");
                            TabletFleet.Reset();
                            screen.DrawNow();
                        }
                    }
                }
            }
            finally
            {
                TabletFleet.Reset();
                UnityEngine.Object.Destroy(tablet);
                TabletUi.Chosen = previous;
                TabletUi.Page = page;
            }

            // Measure search separately so its allocations and latency don't
            // contaminate the active/idle frame samples.
            MeetLine line = default;
            var here = Abs(crews[0].Loco);
            foreach (var step in FindMeetLine(world, new Vector2(here.x, here.z), found => line = found))
                yield return step;
            if (line.Tracks == null)
            {
                Fail("fleetbench route", "no clear reference route");
                yield break;
            }
            var request = LineRequest(world, line.X, line.Y, false);
            var timings = new List<double>(50);
            for (var i = 0; i < 50; i++)
            {
                yield return null;
                var start = Stopwatch.GetTimestamp();
                var route = world.Router.Find(request);
                var elapsed = Stopwatch.GetTimestamp() - start;
                if (route != null)
                    timings.Add(elapsed * 1000.0 / Stopwatch.Frequency);
            }
            Check("fleetbench route", timings.Count == 50,
                $"tracks {line.X} to {line.Y}, {line.Running:F0} m, {timings.Count}/50 searches, ms {Percentiles(timings)}");
        }

        private static Func<long> AllocationCounter()
        {
            // Unity Mono versions differ in what they expose on System.GC.
            try
            {
                var method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", Type.EmptyTypes);
                if (method == null)
                    return null;
                var read = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
                var before = read();
                GC.KeepAlive(new byte[256]);
                return read() > before ? read : null;
            }
            catch (Exception e)
            {
                Line($"fleetbench allocation counter unavailable ({e.GetType().Name})");
                return null;
            }
        }

        private static string Percentiles(List<double> values)
        {
            if (values.Count == 0)
                return "unavailable";
            values.Sort();
            double At(double p) => values[(int)Math.Ceiling(values.Count * p) - 1];
            return $"p50={At(0.5):F3} p95={At(0.95):F3} p99={At(0.99):F3} max={At(1):F3}";
        }

        private static IEnumerator FleetSample(List<Session> crews, int active, Held.EngineerTabletScreen screen, bool open, Func<long> allocated)
        {
            var frames = new List<double>(8192);
            var updates = new List<double>(8192);
            var due = crews.Select(c => c.NextTick).ToArray();
            var ticks = new int[active];
            var late = 0f;
            var visible = true;
            var scans = Host.ScheduledScans;
            var lastMs = Host.UpdateMs;
            var collections = GC.CollectionCount(0);
            var start = Time.realtimeSinceStartup;
            var bytes = allocated?.Invoke() ?? 0;
            while (Time.realtimeSinceStartup - start < 10f)
            {
                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000.0);
                updates.Add(Host.UpdateMs - lastMs);
                lastMs = Host.UpdateMs;
                if (open && !screen.Showing)
                    visible = false;
                for (var i = 0; i < active; i++)
                {
                    if (crews[i].NextTick == due[i])
                        continue;
                    late = Math.Max(late, Time.time - due[i]);
                    due[i] = crews[i].NextTick;
                    ticks[i]++;
                }
            }
            bytes = (allocated?.Invoke() ?? 0) - bytes;
            collections = GC.CollectionCount(0) - collections;
            scans = Host.ScheduledScans - scans;
            var healthy = visible && frames.Count > 0 && !Host.World.Occupancy.ScanIncomplete &&
                crews.Count(c => c.Idle) == crews.Count - active && ticks.All(n => n > 0)
                && crews.Take(active).All(c => c.Engineer.Mode == EngineerMode.Road && c.Engineer.ActiveLeg != null)
                && (active == 0 ? scans == 0 : scans > 0);
            var memory = allocated == null ? "unavailable" : $"{bytes / (double)Math.Max(1, frames.Count):F1}";
            Check($"fleetbench active={active} tablet={(open ? "open" : "closed")}", healthy,
                $"frames={frames.Count} frame_ms {Percentiles(frames)} host_ms {Percentiles(updates)} " +
                $"main_bytes_per_frame={memory} gen0={collections} scans={scans} ticks={ticks.Sum()} " +
                $"worst_lateness_ms={late * 1000:F2} screen_ok={visible}");
        }
    }
}
