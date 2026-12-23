using System;
using System.Collections.Generic;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Driving
{
    public enum WaitKind { Duration, Clearance, Crew, Loaded, Empty, Coupled, Sand, Player }

    /// <summary>A stop wherever the previous order leaves this train. Never a route goal.</summary>
    public sealed class OrderWait
    {
        public WaitKind Kind { get; }
        public string Message { get; }
        public int ClearanceTrack => track;
        public string Status => !Impossible ? status
            : Kind == WaitKind.Crew ? "Crew order canceled or failed. Release or remove the wait to continue."
            : "The car it waits for is gone. Release or remove the wait to continue.";

        /// <summary>What it waits for can never happen now: the crew's order was canceled or failed, or the car is gone.</summary>
        public bool Impossible => !review && !released && (Kind == WaitKind.Crew
            ? target.Outcome != OrderOutcome.Done && !Pending
            : gone != null && gone());

        /// <summary>Long enough, or open-ended, that the train is secured as for a stand with no orders.</summary>
        internal bool LongStand => Kind != WaitKind.Duration || seconds >= 120;
        private readonly string status;
        public bool CanSleep => review || Kind == WaitKind.Player || Kind == WaitKind.Crew;
        private readonly bool review;

        private bool Pending
        {
            get
            {
                if (crew.Mode != EngineerMode.Waypoints || target.Outcome != OrderOutcome.None)
                    return false;
                for (var i = 0; i < crew.Queue.Count; i++)
                    if (crew.Queue[i] == target)
                        return true;
                return false;
            }
        }
        private readonly int track;
        private readonly Func<bool> observe;
        private readonly Func<bool> gone;
        private readonly Engineer crew;
        private readonly Waypoint target;
        private readonly double seconds;
        private bool released;

        private OrderWait(WaitKind kind, string label, int track = -1, Func<bool> observe = null,
            Engineer crew = null, Waypoint target = null, double seconds = 0, bool review = false, Func<bool> gone = null)
        {
            Kind = kind;
            Message = label;
            this.review = review;
            status = review ? "Check and release: wait " + label : "Waiting " + label;
            this.track = track;
            this.observe = observe;
            this.gone = gone;
            this.crew = crew;
            this.target = target;
            this.seconds = seconds;
        }

        public Waypoint Order() => new Waypoint(new TrackPosition(-1, 0))
        {
            Here = true, WaitCondition = this, WaitSeconds = seconds, Label = review ? "for review: " + Message : Message,
        };

        public static OrderWait Duration(int seconds)
        {
            if (seconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(seconds));
            return new OrderWait(WaitKind.Duration, $"for {seconds} s", seconds: seconds);
        }

        public static OrderWait Clearance(int track, string name) =>
            new OrderWait(WaitKind.Clearance, $"until {name} is clear", track: track);

        public static OrderWait Sand() => new OrderWait(WaitKind.Sand, "for at least 50% sand");
        public static OrderWait Player() => new OrderWait(WaitKind.Player, "for your release");

        public static bool NeedsReview(WaitKind kind) => kind == WaitKind.Crew || kind == WaitKind.Loaded
            || kind == WaitKind.Empty || kind == WaitKind.Coupled;

        // A live order or car observer cannot be recreated from its display name.
        // Preserve the original description across repeated saves for the player.
        public static OrderWait ForReview(WaitKind kind, string message)
        {
            if (!NeedsReview(kind) || string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("Invalid wait dependency");
            return new OrderWait(kind, message, review: true);
        }

        /// <param name="gone">Whether the car no longer exists, so the wait can never end by itself.</param>
        public static OrderWait Car(WaitKind kind, string name, Func<bool> observe, Func<bool> gone = null)
        {
            if (kind != WaitKind.Loaded && kind != WaitKind.Empty && kind != WaitKind.Coupled)
                throw new ArgumentOutOfRangeException(nameof(kind));
            var action = kind == WaitKind.Loaded ? "loaded" : kind == WaitKind.Empty ? "empty" : "coupled to this train";
            return new OrderWait(kind, $"until {name} is {action}", observe: observe ?? throw new ArgumentNullException(nameof(observe)), gone: gone);
        }

        // Bind to the exact last order visible at issue time. Cancellation,
        // failed coupling and later replacement must not count as completion.
        public static OrderWait AfterCrew(Engineer requester, Engineer other, string name)
        {
            if (requester == null || other == null || other.Mode != EngineerMode.Waypoints || other.Queue.Count == 0)
                return null;
            var stack = new Stack<Engineer>();
            var seen = new HashSet<Engineer>();
            stack.Push(other);
            while (stack.Count != 0)
            {
                var node = stack.Pop();
                if (node == requester)
                    return null;
                if (!seen.Add(node))
                    continue;
                foreach (var item in node.Queue)
                {
                    var condition = item.WaitCondition;
                    if (condition?.crew != null && !condition.released && condition.Pending)
                        stack.Push(condition.crew);
                }
            }
            return new OrderWait(WaitKind.Crew, $"for {name}'s last order", crew: other, target: other.Queue[other.Queue.Count - 1]);
        }

        public void Release() => released = true;

        /// <summary>Only the player's release ends it: nothing else to watch for, so the engine need not run.</summary>
        public bool NeedsRelease => !released && (review || Kind == WaitKind.Player);

        internal bool Ready(in TrainState train, IEngineerWorld world)
        {
            if (released)
                return true;
            if (review)
                return false;
            switch (Kind)
            {
                case WaitKind.Duration: return true; // ArriveAt counts only time at rest.
                case WaitKind.Clearance:
                    return track >= 0 && track < world.Graph.TrackCount && !world.Occupancy.ScanIncomplete
                        && !world.Occupancy.IsOccupied(track, train.Owner);
                case WaitKind.Crew: return target.Outcome == OrderOutcome.Done;
                case WaitKind.Sand: return train.SandLevel >= 0.5;
                case WaitKind.Player: return false;
                default: return observe();
            }
        }
    }
}
