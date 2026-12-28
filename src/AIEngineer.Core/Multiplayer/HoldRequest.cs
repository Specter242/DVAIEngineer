namespace AIEngineer.Core.Multiplayer
{
    /// <summary>
    /// When an engineer's game asks DvMp to hold its train. DvMp's hold is a request the host may
    /// refuse (another game holds the train), and a sent request says nothing of the answer; so
    /// while the engineer works and the train is not simulated on its game, it asks again now and
    /// then instead of taking the first request as granted.
    /// </summary>
    public static class HoldRequest
    {
        /// <summary>Seconds between requests for a train that has not come to this game.</summary>
        public const float Every = 10f;

        /// <summary>Whether to send a hold now.</summary>
        /// <param name="keep">The engineer works the train.</param>
        /// <param name="asked">A hold was sent and not released since.</param>
        /// <param name="simulatedHere">The train is simulated on this game.</param>
        /// <param name="now">Clock in seconds.</param>
        /// <param name="lastAsked">When the last hold was sent.</param>
        public static bool AskNow(bool keep, bool asked, bool simulatedHere, float now, float lastAsked) =>
            keep && (!asked || !simulatedHere && now - lastAsked >= Every);
    }
}
