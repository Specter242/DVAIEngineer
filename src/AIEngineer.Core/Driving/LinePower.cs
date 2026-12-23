namespace AIEngineer.Core.Driving
{
    /// <summary>Only a positively identified overhead supply can inhibit a departure.</summary>
    public enum LinePower { Unknown, NoVoltage, BreakerOpen, Live }

    public static class OverheadSupply
    {
        public static LinePower Read(float voltage, bool breakerClosed)
        {
            if (!(voltage > 0) || float.IsInfinity(voltage))
                return LinePower.NoVoltage;
            return breakerClosed ? LinePower.Live : LinePower.BreakerOpen;
        }

        // A live section can pull its unpowered MU mate. An unrelated unit
        // elsewhere in the train must never make a dead cab look live.
        public static LinePower WithPartner(this LinePower lead, LinePower partner)
        {
            if (lead == LinePower.Unknown || lead == LinePower.Live || partner == LinePower.Unknown)
                return lead;
            return partner == LinePower.Live || partner == LinePower.BreakerOpen ? partner : lead;
        }

        public static bool Interrupted(this LinePower power) =>
            power == LinePower.NoVoltage || power == LinePower.BreakerOpen;

        public static string Notice(this LinePower power) =>
            power == LinePower.NoVoltage ? "No overhead power. Check the pantograph and line voltage"
            : power == LinePower.BreakerOpen ? "The main breaker is open. Check the electric locomotive's controls"
            : "Loco can't move (engine off?)";
    }
}
