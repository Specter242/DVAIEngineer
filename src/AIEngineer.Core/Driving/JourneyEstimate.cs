using System;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Driving
{
    /// <summary>Approximate running time to the current waypoint, excluding work after arrival.</summary>
    public readonly struct JourneyEstimate
    {
        public readonly bool Available;
        public readonly bool Delayed;
        public readonly double Seconds;
        public readonly double Meters;

        private JourneyEstimate(double seconds, double meters, bool delayed)
        {
            Available = !delayed;
            Delayed = delayed;
            Seconds = seconds;
            Meters = meters;
        }

        private static JourneyEstimate Pending => new JourneyEstimate(0, 0, true);

        /// <summary>Call on a tablet refresh. A hold has no predictable release time.</summary>
        public static JourneyEstimate For(TrackGraph graph, Engineer engineer, in TrainState train)
        {
            if (engineer == null || engineer.Mode != EngineerMode.Waypoints || engineer.Queue.Count == 0)
                return default;
            if (engineer.Reason == EngineerReason.ScheduledWait || engineer.Reason == EngineerReason.WaitImpossible)
                return default;
            if (engineer.OnMeetDetour || engineer.HoldingForStart || engineer.Reason != EngineerReason.None || !train.CanMove || !train.OnTrack)
                return Pending;
            if (engineer.ActiveLeg == null || engineer.Route == null)
                return default;
            // A signal or another train can shorten the current leg's stopping point
            // before the crew actually comes to a halt and reports its wait.
            var last = engineer.LegIndex == engineer.Route.Legs.Count - 1;
            var destination = last ? engineer.FinalLegGoal : engineer.ActiveLeg.Length;
            if (engineer.StopAt < destination)
                return Pending;
            return Calculate(graph, engineer.Route, engineer.LegIndex, engineer.Progress, train, engineer.Settings,
                engineer.Queue[0].Action == WaypointAction.Couple, engineer.FinalLegGoal);
        }

        /// <summary>Integrate travel time over the remaining legs. Does not change or allocate a route.</summary>
        public static JourneyEstimate Calculate(TrackGraph graph, Route route, int legIndex, double progress,
            in TrainState train, EngineerSettings settings, bool coupling = false) =>
            Calculate(graph, route, legIndex, progress, train, settings, coupling, null);

        private static JourneyEstimate Calculate(TrackGraph graph, Route route, int legIndex, double progress,
            in TrainState train, EngineerSettings settings, bool coupling, double? finalGoal)
        {
            if (graph == null || route == null || settings == null || legIndex < 0 || legIndex >= route.Legs.Count
                || double.IsInfinity(progress) || double.IsNaN(progress))
                return default;
            var cap = settings.MaxSpeed;
            if (train.DrivetrainMaxSpeed > 0)
                cap = Math.Min(cap, train.DrivetrainMaxSpeed);
            if (!(cap > 0) || double.IsInfinity(cap))
                return Pending;
            var brakes = train.LightEngine ? settings.LightBraking
                : train.Controls.SlowAir ? settings.SlowAirBraking : settings.TrainBraking;
            // Approximate service acceleration, bounded by available adhesion.
            var acceleration = train.LightEngine ? 0.5 : 0.25;
            if (train.TrainMass > 0 && train.GripForce > 0)
                acceleration = Math.Min(acceleration, train.GripForce / train.TrainMass);
            var seconds = 0.0;
            var meters = 0.0;
            for (var i = legIndex; i < route.Legs.Count; i++)
            {
                var leg = route.Legs[i];
                var start = i == legIndex ? Math.Max(0, progress) : leg.StartOverlap;
                var end = i == route.Legs.Count - 1 && finalGoal.HasValue ? finalGoal.Value : leg.Length;
                var distance = end - start;
                if (distance <= 0)
                    continue;
                meters += distance;
                // A change of ends means a full stop, then changing the reverser and releasing air.
                if (i > legIndex)
                    seconds += 5 + brakes.Delay;
                var entry = i == legIndex ? Math.Max(0, leg.Leader == ConsistEnd.A ? train.SpeedTowardA : -train.SpeedTowardA) : 0;
                var count = Math.Max(1, (int)Math.Ceiling(distance / 30));
                var step = distance / count;
                var sw = 0;
                for (var j = 0; j < count; j++)
                {
                    var from = start + j * step;
                    var at = from + step / 2;
                    var left = end - at;
                    // Include limits under the tail, even on the previous track.
                    var rear = Math.Max(0, from - train.Length);
                    var speed = cap;
                    var last = leg.PieceIndexAt(from + step);
                    for (var k = leg.PieceIndexAt(rear); k <= last; k++)
                    {
                        var piece = leg.Pieces[k];
                        if ((uint)piece.Track >= (uint)graph.TrackCount)
                            return default;
                        var offset = leg.PieceStart(k);
                        var a = piece.From + (int)piece.Direction * Math.Max(0, rear - offset);
                        var b = piece.From + (int)piece.Direction * Math.Min(piece.Length, from + step - offset);
                        speed = Math.Min(speed, graph.Limits(piece.Track).MinLimit(a, b));
                    }
                    while (sw < leg.Switches.Count && leg.Switches[sw].AtDistance + 30 < rear)
                        sw++;
                    if (settings.JunctionSpeed > 0 && sw < leg.Switches.Count && leg.Switches[sw].AtDistance - 2 <= from + step)
                        speed = Math.Min(speed, settings.JunctionSpeed);
                    var position = leg.PositionAt(at);
                    var grades = graph.Grades(position.Track);
                    if (grades != null && grades.Length > 0 && train.TrainMass > 0)
                    {
                        var bin = (int)(position.Offset / graph.Length(position.Track) * grades.Length);
                        var rise = grades[Math.Max(0, Math.Min(bin, grades.Length - 1))] * (int)leg.Pieces[leg.PieceIndexAt(at)].Direction;
                        if (rise > 0)
                        {
                            // Same rolling resistance as ClimbCost. A grip deficit makes arrival uncertain.
                            var force = train.TrainMass * 9.81 * (rise + 0.002);
                            if (train.GripForce > 0 && force > train.GripForce)
                                return Pending;
                            if (train.WheelPower > 0)
                                speed = Math.Min(speed, train.WheelPower / force);
                        }
                    }
                    if (coupling && i == route.Legs.Count - 1 && left <= 50)
                        speed = Math.Min(speed, settings.CouplingRunInSpeed);
                    speed = Math.Min(speed, Math.Sqrt(entry * entry + 2 * acceleration * (at - start)));
                    speed = Math.Min(speed, brakes.SpeedToMeet(0, left));
                    if (!(speed > 0))
                        return Pending;
                    seconds += step / speed;
                }
            }
            return meters > 0 && !double.IsInfinity(seconds) ? new JourneyEstimate(seconds, meters, false) : default;
        }
    }
}
