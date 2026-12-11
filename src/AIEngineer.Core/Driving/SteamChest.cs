using System;

namespace AIEngineer.Core.Driving
{
    public sealed class SteamChest
    {
        /// <summary>Chest gauge pressure, bar, under which a reading says too little to learn from.</summary>
        public const double LearnFrom = 1.5;
        /// <summary>Grip share under which a reading says too little to learn from.</summary>
        public const double LearnGripFrom = 0.10;
        /// <summary>Time constant of the force-per-bar average, s.</summary>
        public const double LearnSeconds = 1.0;
        /// <summary>Time constant of the chest's rate of change, s.</summary>
        public const double RateSeconds = 0.6;

        private double forcePerBar = double.NaN;
        private double last = double.NaN;

        /// <summary>Whether there is a chest reading.</summary>
        public bool Known { get; private set; }

        /// <summary>The chest's gauge pressure, bar.</summary>
        public double Pressure { get; private set; }

        /// <summary>The gauge pressure the chest fills from (the boiler's), bar.</summary>
        public double Feed { get; private set; }

        /// <summary>How fast the chest's pressure is changing, bar a second (smoothed).</summary>
        public double Rate { get; private set; }

        /// <summary>The pull each bar of chest gives standing, N, as learned; NaN until learned.</summary>
        public double ForcePerBar => forcePerBar;

        /// <summary>Forgets what it has learned, for a new start.</summary>
        public void Reset()
        {
            forcePerBar = double.NaN;
            last = double.NaN;
            Rate = 0;
            Known = false;
        }

        /// <summary>
        /// Takes a reading: <paramref name="chest"/> and <paramref name="feed"/> absolute bar as
        /// the game gives them (NaN for none), <paramref name="grip"/> the loco's pull as a share
        /// of <paramref name="gripForce"/>, the rail's grip limit now, N (0 for unknown).
        /// It learns only from readings taken <paramref name="standing"/> and not slipping.
        /// </summary>
        public void Observe(double chest, double feed, double grip, double gripForce, bool standing, bool slipping, double dt)
        {
            if (double.IsNaN(chest) || double.IsNaN(feed) || dt <= 0)
            {
                Reset();
                return;
            }
            Known = true;
            Pressure = Math.Max(0, chest - 1);
            Feed = Math.Max(0, feed - 1);
            if (!double.IsNaN(last))
                Rate += ((Pressure - last) / dt - Rate) * Math.Min(1, dt / RateSeconds);
            last = Pressure;
            if (standing && !slipping && Pressure >= LearnFrom && grip >= LearnGripFrom && gripForce > 0)
            {
                var sample = grip * gripForce / Pressure;
                forcePerBar = double.IsNaN(forcePerBar) ? sample : forcePerBar + (sample - forcePerBar) * Math.Min(1, dt / LearnSeconds);
            }
        }

        /// <summary>The chest gauge pressure, bar, that pulls <paramref name="force"/> N standing; NaN until learned. Never more than the feed.</summary>
        public double ChestFor(double force)
        {
            if (!Known || double.IsNaN(forcePerBar) || forcePerBar <= 0)
                return double.NaN;
            return Math.Min(Feed, force / forcePerBar);
        }

        /// <summary>Whether the chest, at the rate it is rising, will reach <paramref name="target"/> gauge bar within <paramref name="lead"/> s.</summary>
        public bool WillReach(double target, double lead) =>
            Known && !double.IsNaN(target) && Pressure + Math.Max(0, Rate) * lead >= target;
    }
}
