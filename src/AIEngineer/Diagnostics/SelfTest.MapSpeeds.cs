#if !PUBLIC_RELEASE
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using AIEngineer.Core.Tracks;
using AIEngineer.Game;
using UnityEngine;

namespace AIEngineer.Diagnostics
{
    internal static partial class SelfTest
    {
        private static IEnumerator MapSpeedsPart()
        {
            var world = Host.World;
            var graph = world.Graph;
            world.ScanCars();
            var plain = Slopes(world, (h, span) => span >= 700 && Math.Abs(h[h.Length - 1] - h[0]) <= 0.012 * span);

            // A long main track whose end is a switch set for the line's own leg.
            (Slope From, TrackEnd End, int Leg)? over = null;
            (Slope From, TrackEnd End)? into = null;
            foreach (var s in plain.OrderByDescending(p => p.Length))
            {
                foreach (var end in new[] { TrackEnd.Start, TrackEnd.End })
                {
                    var limits = graph.Limits(s.Track);
                    var at = graph.OffsetOf(s.Track, end);
                    var mid = graph.Length(s.Track) / 2;
                    if (limits.MinLimit(mid, at) < 40 / 3.6)
                    {
                        if (into == null && limits.LimitAt(mid) >= 40 / 3.6 && limits.LimitAt(at) <= 17 / 3.6)
                            into = (s, end);
                        continue;
                    }
                    foreach (var link in graph.Links(s.Track, end))
                    {
                        if (over != null || !link.NeedsJunction || graph.Junction(link.Junction).StemTrack != s.Track || world.SelectedBranch(link.Junction) != link.Branch
                            || graph.Length(link.Track) > 80 || graph.Limits(link.Track).LimitAt(0) < 40 / 3.6)
                            continue;
                        var next = graph.Links(link.Track, link.End == TrackEnd.Start ? TrackEnd.End : TrackEnd.Start);
                        if (next.Length == 1 && graph.Length(next[0].Track) >= 300 && !world.Occupancy.IsOccupied(next[0].Track, int.MinValue))
                            over = (s, end, link.Track);
                    }
                }
            }
            if (over == null)
                Fail("mapspeeds: over a main-line switch", "no such track clear: does this map post speeds?");
            else
                yield return Caught("mapspeeds: over a main-line switch", PostedRun(world, "mapspeeds: over a main-line switch", over.Value.From, over.Value.End, over.Value.Leg));
            if (into == null)
                Line("mapspeeds: no clear track posts a drop to yard speed along its own length");
            else
                yield return Caught("mapspeeds: into slower track", PostedRun(world, "mapspeeds: into slower track", into.Value.From, into.Value.End, -1));
        }

        private static IEnumerator PostedRun(World world, string name, Slope from, TrackEnd end, int leg)
        {
            var graph = world.Graph;
            yield return BuildTrain(world, from, new[] { "LocoDE2" }, 0, false, true);
            var cars = builtCars;
            if (cars == null)
            {
                Fail(name, $"couldn't place the loco on {from.Name}");
                yield break;
            }
            var loco = cars[0];
            var s = Host.SessionFor(loco, true);
            yield return HeldOnItsBrakes(s, cars);
            for (var w = 0; w < 25 && !s.Controls.EngineRunning; w++)
                yield return new WaitForSeconds(1f);
            var mid = graph.Length(from.Track) / 2;
            var a = Host.Network.MapPointAt(new TrackPosition(from.Track, mid));
            var b = Host.Network.MapPointAt(new TrackPosition(from.Track, mid + (end == TrackEnd.End ? 30 : -30)));
            var f = loco.transform.forward;
            s.SetRoad(f.x * (b.x - a.x) + f.z * (b.y - a.y) > 0, 72 / 3.6);
            float elapsed = 0, top = 0, over = 0, atLeg = float.NaN, past = 0, fast = 0, longestFast = 0;
            var worst = "";
            var slowest = double.PositiveInfinity;
            while (elapsed < 360 && past < 30 && !loco.derailed)
            {
                yield return new WaitForSeconds(0.25f);
                elapsed += 0.25f;
                var v = Mathf.Abs(loco.GetForwardSpeed()) * 3.6f;
                top = Mathf.Max(top, v);
                var track = loco.FrontBogie.track;
                if (track == null || !Host.Network.TryGetTrack(track, out var t))
                    continue;
                var limit = graph.Limits(t).LimitAt(loco.FrontBogie.traveller.Span) * 3.6;
                slowest = Math.Min(slowest, limit);
                if (v - limit > over)
                {
                    over = v - (float)limit;
                    worst = string.Format(CultureInfo.InvariantCulture, "{0:F1} against {1:F1} at t={2:F0}", v, limit, elapsed);
                }
                fast = v - limit > 3 ? fast + 0.25f : 0;
                longestFast = Mathf.Max(longestFast, fast);
                if (t == leg)
                    atLeg = float.IsNaN(atLeg) ? v : Mathf.Min(atLeg, v);
                // Past the switch, or down on the slow track, for half a minute.
                if (leg >= 0 ? !float.IsNaN(atLeg) : limit <= 17)
                    past += 0.25f;
                if (elapsed % 5 == 0)
                    Line(string.Format(CultureInfo.InvariantCulture, "  {0}: t={1:F0} {2} {3:F1} km/h, posted and curve limit {4:F1} | {5}", name, elapsed, track.name, v, limit, s.Engineer.Status));
            }
            // A limit may be met a little fast as the brakes catch up with the curve to it, not run through.
            var ok = !loco.derailed && past >= 30 && over <= 8 && longestFast <= 5 && (leg < 0 || atLeg >= 30);
            Check(name, ok, string.Format(CultureInfo.InvariantCulture, "{0}: top {1:F1} km/h, {2}lowest limit met {3:F1}, at most {4:F1} over a limit ({7}; more than 3 over for {8:F1} s at a time), {5:F0} s{6}",
                from.Name, top, leg >= 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F1} over the switch, ", atLeg) : "", slowest, over, elapsed, loco.derailed ? ", DERAILED" : "", worst, longestFast));
            s.Stop(secure: true);
            yield return new WaitForSeconds(5);
            yield return ClearSpawned(cars);
        }
    }
}
#endif
