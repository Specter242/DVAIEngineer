#if !PUBLIC_RELEASE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;
using AIEngineer.Game;
using DV.ThingTypes;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    /// <summary>
    /// "mainline" (#327), with Double Track (--mod-dir): a light DE2 sent past
    /// a passing siding, and along double track, each way, where the plain
    /// shortest route would take the siding or the left; it must run on the
    /// main, and on the right.
    /// </summary>
    internal static partial class SelfTest
    {
        private static IEnumerator MainLinePart()
        {
            var world = Host.World;
            world.ScanCars();
            foreach (var sidings in new[] { true, false })
            {
                var name = sidings ? "mainline: past a passing siding" : "mainline: double track";
                var found = FindLineRun(world, sidings, out var a, out var b);
                if (!found)
                {
                    Fail(name, "no such run on this map, clear, where the plain route differs: is Double Track loaded?");
                    continue;
                }
                yield return Caught(name, LineRun(world, name, a, b));
            }
        }

        private static RouteRequest LineRequest(World world, int from, int to, bool plain)
        {
            var g = world.Graph;
            var request = new RouteRequest
            {
                EndA = new TrackPosition(from, g.Length(from) / 2 - 7),
                OutwardA = TrackDirection.Backward,
                EndB = new TrackPosition(from, g.Length(from) / 2 + 7),
                OutwardB = TrackDirection.Forward,
                TrainLength = 14,
                Goal = new TrackPosition(to, g.Length(to) / 2),
                Blocked = (t, x, y) => world.Occupancy.IsStanding(t, x, y, int.MinValue),
            };
            if (plain)
                request.PassingSidingPenalty = request.WrongHandPenalty = 0;
            return request;
        }

        private static bool OffLine(TrackGraph g, Route r) =>
            r.Legs.SelectMany(l => l.Pieces).Any(p => g.Preference.SidingShare(p.Track) > 0 || g.Preference.WrongHand(p.Track, p.Direction));

        /// <summary>Two tracks either side of a siding or a double-track section, to run between both ways.</summary>
        private static bool FindLineRun(World world, bool sidings, out int a, out int b)
        {
            var g = world.Graph;
            List<int> Beyond(int track, TrackEnd end)
            {
                var found = new List<int>();
                var ends = new List<(int Track, TrackEnd Entered)>(g.Links(track, end).Select(l => (l.Track, l.End)));
                for (var depth = 0; depth < 4; depth++)
                {
                    foreach (var (t, _) in ends)
                    {
                        if (g.Length(t) > 120 && g.YardOf(t) < 0 && !g.Preference.IsDouble(t) && LinePreference.RoleOf(Host.Network.Tracks[t].name) == LineRole.None
                            && !world.Occupancy.IsOccupied(t, int.MinValue) && !found.Contains(t))
                            found.Add(t);
                    }
                    ends = ends.SelectMany(e => g.Links(e.Track, e.Entered.Other())).Select(l => (l.Track, l.End)).Distinct().ToList();
                }
                return found;
            }
            for (var t = 0; t < g.TrackCount; t++)
            {
                if (sidings ? !(g.Preference.SidingShare(t) > 0.9) : !g.Preference.IsDouble(t))
                    continue;
                if (g.Length(t) > 1500)
                    continue;
                foreach (var x in Beyond(t, TrackEnd.Start))
                {
                    foreach (var y in Beyond(t, TrackEnd.End))
                    {
                        if (x == y)
                            continue;
                        var plain = world.Router.Find(LineRequest(world, x, y, true));
                        var back = world.Router.Find(LineRequest(world, y, x, true));
                        var kept = world.Router.Find(LineRequest(world, x, y, false));
                        var keptBack = world.Router.Find(LineRequest(world, y, x, false));
                        if (plain == null || back == null || kept == null || keptBack == null || kept.Running > 4000 || keptBack.Running > 4000
                            || kept.Reversals + keptBack.Reversals > 0 || !(OffLine(g, plain) || OffLine(g, back)) || OffLine(g, kept) || OffLine(g, keptBack))
                            continue;
                        a = x;
                        b = y;
                        Line($"plain shortest: {(OffLine(g, plain) ? "off" : "on")} the preferred track out, {(OffLine(g, back) ? "off" : "on")} back");
                        return true;
                    }
                }
            }
            a = b = -1;
            return false;
        }

        private static IEnumerator LineRun(World world, string name, int a, int b)
        {
            var g = world.Graph;
            var spot = Host.Network.MapPointAt(new TrackPosition(a, g.Length(a) / 2));
            PlayerManager.TeleportPlayer(new Vector3((float)spot.x, 0, (float)spot.y) + WorldMover.currentMove + Vector3.up * 200, Quaternion.identity, null, useRotation: false);
            yield return new WaitForSeconds(8);
            var de2 = DV.Globals.G.Types.Liveries.First(l => l.id == "LocoDE2");
            var cars = SpawnTestTrain(new List<TrainCarLivery> { de2 }, world.Network.Tracks[a], g.Length(a) / 2 - 7, false);
            if (cars == null || cars.Count == 0)
            {
                Fail(name, $"the loco couldn't be spawned on {Host.Network.Describe(a)}");
                yield break;
            }
            var loco = cars[0];
            yield return new WaitForSeconds(3);
            DV.Simulation.Controllers.StartupHelper.Startup(loco);
            world.ScanCars();
            var s = Host.SessionFor(loco, true);
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                var way = $"{name}, {world.Network.Tracks[from].name} to {world.Network.Tracks[to].name}";
                var goal = new TrackPosition(to, g.Length(to) / 2);
                s.Engineer.GoTo(new Waypoint(goal) { Label = "self-test" });
                var ran = new List<string>();
                var wrong = new List<string>();
                float elapsed = 0, lastSpan = 0;
                var last = -1;
                while (elapsed < 900 && s.Engineer.Queue.Count > 0 && s.Engineer.Mode == EngineerMode.Waypoints && !loco.derailed)
                {
                    yield return new WaitForSeconds(1);
                    elapsed += 1;
                    var rail = loco.FrontBogie.track;
                    if (rail == null || !Host.Network.TryGetTrack(rail, out var on))
                        continue;
                    var span = (float)loco.FrontBogie.traveller.Span;
                    if (on != last)
                        ran.Add(rail.name);
                    else if (Mathf.Abs(span - lastSpan) > 0.5f
                             && (g.Preference.SidingShare(on) > 0 || g.Preference.WrongHand(on, span > lastSpan ? TrackDirection.Forward : TrackDirection.Backward))
                             && !wrong.Contains(rail.name))
                        wrong.Add(rail.name);
                    last = on;
                    lastSpan = span;
                    if (elapsed % 30 == 0)
                        Trace(s, name, elapsed);
                }
                var after = s.Read();
                var gap = Math.Min(Gap(after.EndA, goal), Gap(after.EndB, goal));
                var ok = !loco.derailed && gap < 6 && wrong.Count == 0;
                Check(way, ok, $"{elapsed:F0} s, {gap:F1} m from the goal, over {string.Join(" > ", ran)}; on a siding or the left: {(wrong.Count == 0 ? "none" : string.Join(", ", wrong))}; '{s.Engineer.Status}'");
                if (!ok)
                    break;
            }
            s.Stop(secure: true);
            yield return new WaitForSeconds(3);
            yield return ClearSpawned(cars);
        }
    }
}
#endif
