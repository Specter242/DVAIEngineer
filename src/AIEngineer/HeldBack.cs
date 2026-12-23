namespace AIEngineer
{
    /// <summary>
    /// Features built and self-tested but not offered to players yet. A public
    /// build shows no way into them; every other build keeps them, so the
    /// self-test still runs them. Build with -p:HoldBack=true to see the
    /// public build's tablet with the self-test in it.
    /// </summary>
    internal static class HeldBack
    {
#if PUBLIC_RELEASE || HOLD_BACK
        private const bool Offered = false;
#else
        private const bool Offered = true;
#endif

        /// <summary>A free loco sent to couple to and help the player's stalled train (#431).</summary>
        public static bool Rescue => Offered;

        /// <summary>An idle loco taking accepted jobs in its territory by itself (#430).</summary>
        public static bool DepotDuty => Offered;

        /// <summary>Buying at a service pit from the tablet (#427). Its checks and trips to the pit stay.</summary>
        public static bool PitPayment => Offered;
    }
}
