namespace AIEngineer.Core.Driving
{
    public enum ServicePolicy { Manual, Confirm, Automatic }
    public enum ServiceDecision { Refused, Waiting, BuyOnce }

    /// <summary>Authority for one displayed item, never an open budget.
    /// The caller binds the item to the car, resource, quantity and register,
    /// and verifies those identities again immediately before checkout.</summary>
    public sealed class ServiceAuthorization
    {
        public const int MaxLimit = 5000;
        public const int Lifetime = 30;
        private readonly double amount;
        private readonly double expires;
        private readonly ServicePolicy policy;
        private bool active;
        private bool waiting;

        public ServiceAuthorization(ServicePolicy policy, int limit, double amount, double now)
        {
            this.policy = policy;
            this.amount = amount;
            expires = now + Lifetime;
            active = (policy == ServicePolicy.Confirm || policy == ServicePolicy.Automatic)
                && limit > 0 && limit <= MaxLimit && amount > 0 && amount <= limit
                && now >= 0 && now < double.PositiveInfinity;
        }

        // Consume before calling the game's register. A refusal or exception
        // after the register has debited the cash must never trigger a retry.
        public ServiceDecision Check(double now, bool sameItem, double total, double deposited, bool confirm)
        {
            if (active && sameItem && now >= expires - Lifetime && now < expires
                && total == amount && deposited >= 0 && deposited <= amount)
            {
                // An automatic approval must start with a fresh empty deposit.
                // Never consume money that arrived before the arm press.
                if (policy == ServicePolicy.Automatic && !waiting)
                {
                    if (deposited != 0)
                    {
                        active = false;
                        return ServiceDecision.Refused;
                    }
                    waiting = true;
                }
                if (deposited == amount && (policy == ServicePolicy.Automatic || confirm))
                {
                    active = false;
                    return ServiceDecision.BuyOnce;
                }
                if (policy == ServicePolicy.Automatic)
                    return ServiceDecision.Waiting;
            }
            active = false;
            return ServiceDecision.Refused;
        }
    }
}
