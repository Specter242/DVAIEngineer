using System;

namespace AIEngineer.Core.Driving
{
    /// <summary>Maps a requested flow to a known cab control. Unknown and two-position controls are on/off.</summary>
    public readonly struct SandControl
    {
        private readonly int steps;

        public SandControl(bool notched, int positions)
        {
            steps = notched ? Math.Max(1, positions - 1) : -1;
        }

        public float Setting(float amount)
        {
            if (amount <= 0f)
                return 0f;
            if (steps < 0)
                return amount;
            if (steps <= 1)
                return 1f;
            // Keep at least one notch of sand and never round below the requested grip.
            return (float)Math.Ceiling(amount * steps) / steps;
        }

        internal static float PreventiveBurst(double adhesion, double unsandedGrip) =>
            adhesion >= SpeedController.SnowAdhesion && unsandedGrip < 1 ? 0.5f : 1f;
    }
}
