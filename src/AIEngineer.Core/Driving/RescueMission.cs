using System;

namespace AIEngineer.Core.Driving
{
    public enum RescuePhase { Approach, Helping, Returning, Complete, Canceled }

    /// <summary>A rescue owns only its approach and home orders. Reaching an
    /// approach goal never authorizes assistance without a verified joint.</summary>
    public sealed class RescueMission
    {
        public RescuePhase Phase { get; private set; } = RescuePhase.Approach;
        public Waypoint Move { get; private set; }
        public int Owner { get; }

        public RescueMission(Waypoint pickup)
        {
            if (pickup == null || pickup.Action != WaypointAction.Couple || !pickup.PickupOwner.HasValue)
                throw new ArgumentException("Rescue requires a named train", nameof(pickup));
            pickup.RescueApproach = true;
            Move = pickup;
            Owner = pickup.PickupOwner.Value;
        }

        public void Cancel()
        {
            if (Phase != RescuePhase.Complete)
                Phase = RescuePhase.Canceled;
        }

        public bool CheckMove(bool ownsHead, bool routeUnavailable)
        {
            if (Phase != RescuePhase.Approach && Phase != RescuePhase.Returning)
                return false;
            if (Phase == RescuePhase.Returning && Move.Outcome == OrderOutcome.Done)
                Phase = RescuePhase.Complete;
            else if (!ownsHead || routeUnavailable || Move.Outcome != OrderOutcome.None)
                Cancel();
            return Phase != RescuePhase.Canceled;
        }

        public bool MayCouple(int owner, double helperSpeed, double targetSpeed) =>
            Phase == RescuePhase.Approach && Move.Outcome == OrderOutcome.None && owner == Owner
            && Math.Abs(helperSpeed) <= 1 && Math.Abs(targetSpeed) < Engineer.StandingSpeed;

        public bool Joined(bool verified)
        {
            if (Phase != RescuePhase.Approach || !verified || Move.Outcome != OrderOutcome.None)
            {
                Cancel();
                return false;
            }
            Phase = RescuePhase.Helping;
            return true;
        }

        public const double MaxDetachGrade = 0.002;

        public static double RailGrade(double x, double rise, double z)
        {
            var run = Math.Sqrt(x * x + z * z);
            return run > 0 && !double.IsInfinity(run) ? Math.Abs(rise) / run : double.PositiveInfinity;
        }

        // An unsafe release request leaves a working helper attached. The
        // player can secure the train and request release again.
        public bool MayDetach(bool originalJoint, bool leadSecured, bool helperSecured, double speed, double maxGrade) =>
            Phase == RescuePhase.Helping && originalJoint && leadSecured && helperSecured
            && Math.Abs(speed) < Engineer.StandingSpeed && Math.Abs(maxGrade) <= MaxDetachGrade;

        public bool Detached(bool isolated, Waypoint home)
        {
            if (Phase != RescuePhase.Helping || !isolated || home == null || home.Action != WaypointAction.Stop)
            {
                Cancel();
                return false;
            }
            Move = home;
            Phase = RescuePhase.Returning;
            return true;
        }
    }
}
