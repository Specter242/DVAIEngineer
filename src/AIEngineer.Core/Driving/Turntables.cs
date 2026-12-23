using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Driving
{
    /// <summary>Only the live world may move a bridge. A successful request still requires a fresh plan.</summary>
    public interface ITurntableControl
    {
        bool TryAlign(Waypoint order, TrainState train, ConsistEnd? leader, bool avoid, double maxSpeed);
    }

    public static class Turntables
    {
        // Include our own couplers and the margins of disconnected spokes, where overhang can foul the pit.
        public static bool ClearApproach(OccupancyIndex cars, int track, double length, TrackEnd end)
        {
            var joint = end == TrackEnd.Start ? 0 : length;
            return !cars.ScanIncomplete && !cars.IsOccupied(track, joint - 3, joint + 3, int.MinValue)
                && !cars.IsMovingWithin(track, joint - 50, joint + 50, int.MinValue);
        }

        public static bool UsesBridge(Route route, int bridge)
        {
            if (route != null)
                foreach (var leg in route.Legs)
                    foreach (var piece in leg.Pieces)
                        if (piece.Track == bridge)
                            return true;
            return false;
        }
    }
}
