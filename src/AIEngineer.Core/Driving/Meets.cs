using System.Collections.Generic;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Driving
{
    /// <summary>Which crew should try a detour first. This never grants movement authority.</summary>
    public enum MeetPreference { Auto, Priority, Yield }

    /// <summary>
    /// What the engineers driving at the moment tell each other: whose train
    /// each drives, and which train, if any, holds it up where it stands.
    /// Two engineers each held up by the other's train have met face to face
    /// on one line; one of them gives way (<see cref="Gives"/>). Kept by the
    /// game side's world, one for all its engineers, and read on the game's
    /// thread only. An entry not renewed for a few scans of the cars has
    /// gone (the engineer stopped, or its train took a new id).
    /// </summary>
    public sealed class MeetBoard
    {
        /// <summary>Scans of the cars (two a second) an entry outlives its last renewal.</summary>
        public const int Lifetime = 4;

        /// <summary>Trains within this of the same length count as alike, m: the higher id gives way.</summary>
        public const double SameLength = 5;

        private struct Entry
        {
            public Engineer Engineer;
            public int WaitingOn;
            public double Length;
            public int Seen;
        }

        private readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();
        private readonly List<int> expired = new List<int>();
        private int scan;

        /// <summary>Number of trains with a current report.</summary>
        public int Count => entries.Count;

        /// <summary>A scan of the cars: entries not renewed for <see cref="Lifetime"/> of them have gone.</summary>
        public void NextScan()
        {
            scan++;
            // Reuse the scratch list. Mono cannot remove entries during enumeration.
            expired.Clear();
            foreach (var pair in entries)
                if (scan - pair.Value.Seen > Lifetime)
                    expired.Add(pair.Key);
            foreach (var owner in expired)
                entries.Remove(owner);
        }

        internal void Report(int owner, Engineer engineer, int waitingOn, double length)
        {
            entries[owner] = new Entry { Engineer = engineer, WaitingOn = waitingOn, Length = length, Seen = scan };
        }

        /// <summary>The engineer drives no more (its orders ended or were cleared).</summary>
        internal void Leave(int owner, Engineer engineer)
        {
            if (entries.TryGetValue(owner, out var e) && ReferenceEquals(e.Engineer, engineer))
                entries.Remove(owner);
        }

        internal bool TryGet(int owner, out Engineer engineer, out int waitingOn, out double length)
        {
            if (entries.TryGetValue(owner, out var e))
            {
                engineer = e.Engineer;
                waitingOn = e.WaitingOn;
                length = e.Length;
                return true;
            }
            engineer = null;
            waitingOn = -1;
            length = 0;
            return false;
        }

        /// <summary>A claim only coordinates other crews looking for refuge. It lapses
        /// with the report and grants no permission to enter track or throw points.</summary>
        public bool SidingClaimed(int track, Engineer except = null)
        {
            foreach (var pair in entries)
            {
                var crew = pair.Value.Engineer;
                if (!ReferenceEquals(crew, except) && crew.ChosenSiding == track)
                    return true;
            }
            return false;
        }

        internal bool HasOther(int owner) => entries.Count > 1 || (entries.Count == 1 && !entries.ContainsKey(owner));

        // Only compare the current leg. A route after a reversal is not a
        // commitment to enter this section. An entrant already between loops
        // wins outright. At opposite exits both crews use the same tie-break.
        internal int Opponent(TrackGraph graph, SwitchSetting exit, Engineer crew, int owner, double length)
        {
            var junction = graph.Junction(exit.Junction);
            if (!IsLoop(graph, junction, exit.Branch, length))
                return -1;
            foreach (var pair in entries)
            {
                var other = pair.Value.Engineer;
                var leg = other.ActiveLeg;
                if (pair.Key == owner || ReferenceEquals(crew, other) || leg == null ||
                    other.Mode != EngineerMode.Waypoints || other.OnMeetDetour || other.Paused)
                    continue;
                var inside = true;
                for (var i = 0; i < leg.Switches.Count; i++)
                {
                    var sw = leg.Switches[i];
                    if (sw.AtDistance <= other.Progress)
                        continue;
                    var before = leg.Pieces[leg.PieceIndexAt(sw.AtDistance - 0.01)];
                    var points = graph.Junction(sw.Junction);
                    if (before.Track == points.StemTrack && before.Direction.ExitEnd() == points.StemEnd)
                    {
                        if (sw.Junction == exit.Junction && (inside ||
                            Gives(length, owner, crew.MeetPreference, pair.Value.Length, pair.Key, other.MeetPreference)))
                            return pair.Key;
                        break;
                    }
                    if (!inside || !IsLoop(graph, points, sw.Branch, pair.Value.Length))
                        break;
                    inside = false;
                }
            }
            return -1;
        }

        // Follow plain joints back from each branch. A yard spur or a fork
        // with no common far turnout isn't a passing loop.
        private static bool IsLoop(TrackGraph graph, JunctionInfo junction, int branch, double length)
        {
            var far = FarEnd(branch, out var room);
            if (far < 0 || room < length + 2 * Engineer.AsideClear)
                return false;
            for (var i = 0; i < junction.Branches.Length; i++)
                if (i != branch && FarEnd(i, out _) == far)
                    return true;
            return false;

            int FarEnd(int index, out double distance)
            {
                var (track, end) = junction.Branches[index];
                distance = 0;
                for (var n = 0; n < graph.TrackCount; n++)
                {
                    distance += graph.Length(track);
                    var links = graph.Links(track, end.Other());
                    if (links.Length != 1)
                        break;
                    var link = links[0];
                    if (link.NeedsJunction)
                        return link.Junction;
                    track = link.Track;
                    end = link.End;
                }
                return -1;
            }
        }

        public static bool Gives(double length, int owner, MeetPreference preference,
            double otherLength, int otherOwner, MeetPreference otherPreference)
        {
            if (preference != otherPreference)
                return preference == MeetPreference.Yield || otherPreference == MeetPreference.Priority;
            return Gives(length, owner, otherLength, otherOwner);
        }

        /// <summary>
        /// Of two trains met face to face, whether the first gives way: the
        /// shorter one, as it fits more places to step aside into; of two
        /// alike, the one with the higher id, so both engineers agree.
        /// </summary>
        public static bool Gives(double length, int owner, double otherLength, int otherOwner)
        {
            if (length < otherLength - SameLength)
                return true;
            if (otherLength < length - SameLength)
                return false;
            return owner > otherOwner;
        }
    }
}
