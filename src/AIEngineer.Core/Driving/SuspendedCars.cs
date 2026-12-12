using System;
using AIEngineer.Core.Routing;

namespace AIEngineer.Core.Driving
{
    /// <summary>What to do about cars another mod holds out of the world on the way of an order.</summary>
    public enum SuspendedCarsStep
    {
        /// <summary>Too far off to matter yet, or none on the way.</summary>
        RunOn,

        /// <summary>Near enough to want them back, and far enough to run on meanwhile.</summary>
        AskAndRunOn,

        /// <summary>As near as the train may go without them: it waits.</summary>
        AskAndHold,
    }

    /// <summary>
    /// When an engineer minds cars suspended far from the player (Persistent
    /// Jobs). Only cars on the tracks it has still to run count, and only as
    /// it comes near them: it asks for them <see cref="AskWithin"/> before its
    /// stopping distance, and holds only once it can do no more than stop
    /// short of them. A yard suspended again while the train is miles out
    /// used to stop it on the road each time (a player, 2026-12-12).
    /// </summary>
    public sealed class SuspendedCars
    {
        /// <summary>The cars are asked for this far before the train must start to stop for them, m: 100 s at 108 km/h.</summary>
        public const double AskWithin = 3000;

        /// <summary>The hold starts this far before the train must start to stop for them, m.</summary>
        public const double HoldMargin = 200;

        /// <summary>Whether the train is held for them. It stays held until <see cref="Reset"/>: stopping shortens its stopping distance.</summary>
        public bool Holding { get; private set; }

        public void Reset() => Holding = false;

        /// <param name="distance">How far the train has to run to the nearest of them, m; infinite for none on its way.</param>
        /// <param name="stopping">The train's stopping distance now, m.</param>
        public SuspendedCarsStep Next(double distance, double stopping)
        {
            // None on its way (any more): what is left of a hold is the caller's to end.
            if (double.IsPositiveInfinity(distance))
                return SuspendedCarsStep.RunOn;
            if (distance <= stopping + HoldMargin)
                Holding = true;
            if (Holding)
                return SuspendedCarsStep.AskAndHold;
            return InReach(distance, stopping) ? SuspendedCarsStep.AskAndRunOn : SuspendedCarsStep.RunOn;
        }

        public static bool InReach(double distance, double stopping) => distance <= stopping + AskWithin;

        /// <summary>How far the train has still to run on its route, m.</summary>
        public static double Remaining(Route route, int legIndex, double progress)
        {
            var left = 0.0;
            for (var i = Math.Max(0, legIndex); i < route.Legs.Count; i++)
                left += route.Legs[i].Length - Start(route.Legs[i], i == legIndex, progress);
            return left;
        }

        /// <summary>How far the train has to run to the first track for which <paramref name="on"/> is true, m; infinite for none.</summary>
        public static double DistanceTo(Route route, int legIndex, double progress, Func<int, bool> on)
        {
            var run = 0.0;
            for (var i = Math.Max(0, legIndex); i < route.Legs.Count; i++)
            {
                var leg = route.Legs[i];
                var start = Start(leg, i == legIndex, progress);
                for (var p = 0; p < leg.Pieces.Count; p++)
                {
                    var from = leg.PieceStart(p);
                    if (from + leg.Pieces[p].Length >= start && on(leg.Pieces[p].Track))
                        return run + Math.Max(0, from - start);
                }
                run += leg.Length - start;
            }
            return double.PositiveInfinity;
        }

        private static double Start(RouteLeg leg, bool current, double progress) =>
            current ? Math.Max(0, Math.Min(leg.Length, progress)) : leg.StartOverlap;
    }
}
