namespace AIEngineer.Core.Driving
{
    /// <summary>
    /// How long one order has stood stuck in one way (no route to it, or held
    /// by cars ahead), for the job and yard runs that plan round it after a
    /// while. A different order, or the trouble clearing, starts it afresh.
    /// </summary>
    public sealed class OrderStall
    {
        private readonly double limit;
        private Waypoint order;
        private double since;

        /// <param name="limit">Seconds an order may stand stuck before <see cref="Expired"/> says so.</param>
        public OrderStall(double limit)
        {
            this.limit = limit;
        }

        public void Reset() => order = null;

        /// <summary>
        /// Call each tick with the order at the head of the queue. True once it
        /// has been stuck for the limit, and then the count starts again.
        /// <paramref name="unsure"/> is a tick that says nothing either way (the
        /// engineer replanning between tries): it neither starts nor ends a count.
        /// </summary>
        public bool Expired(Waypoint head, bool stuck, double now, bool unsure = false)
        {
            if (!stuck && !unsure)
            {
                order = null;
                return false;
            }
            if (!ReferenceEquals(order, head))
            {
                order = stuck ? head : null;
                since = now;
                return false;
            }
            if (head == null || now - since < limit)
                return false;
            order = null;
            return true;
        }
    }
}
