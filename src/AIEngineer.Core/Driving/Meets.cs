using System.Collections.Generic;

namespace AIEngineer.Core.Driving
{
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
        private int scan;

        /// <summary>A scan of the cars: entries not renewed for <see cref="Lifetime"/> of them have gone.</summary>
        public void NextScan() => scan++;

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
            if (entries.TryGetValue(owner, out var e) && scan - e.Seen <= Lifetime)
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
