using System;
using System.Reflection;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Game
{
    /// <summary>
    /// The speeds a custom map posts on its tracks: Mapify's
    /// AuthoredTrackSpeed, a component beside the RailTrack. Read by
    /// reflection, as Mapify is optional and not every version has it.
    /// </summary>
    internal sealed class MapSpeeds
    {
        private const string ComponentName = "Mapify.Editor.AuthoredTrackSpeed";

        private readonly Type component;
        private readonly FieldInfo from, to, forward, reverse;
        private int read, bad;

        private MapSpeeds(Type component)
        {
            from = component?.GetField("fromFractions");
            to = component?.GetField("toFractions");
            forward = component?.GetField("forwardMph");
            reverse = component?.GetField("reverseMph");
            if (from != null && to != null && forward != null && reverse != null)
                this.component = component;
            else if (component != null)
                Main.Warn("Mapify's track speeds aren't in the form known here; limits come from the curves alone");
        }

        public static MapSpeeds Find()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(ComponentName, throwOnError: false);
                if (type != null)
                    return new MapSpeeds(type);
            }
            return new MapSpeeds(null);
        }

        /// <summary>The track's posted limits, or null where the map posts none.</summary>
        public SpeedLimitProfile Of(RailTrack track, double length)
        {
            if (component == null)
                return null;
            var source = track.GetComponent(component);
            if (source == null)
                return null;
            var profile = PostedSpeed.FromIntervals(length, from.GetValue(source) as float[], to.GetValue(source) as float[],
                forward.GetValue(source) as int[], reverse.GetValue(source) as int[]);
            if (profile != null)
                read++;
            else if (bad++ == 0)
                Main.Warn($"The map's posted speeds on '{track.name}' can't be used; its curves set the limit there");
            return profile;
        }

        public override string ToString() => bad == 0 ? $"{read} with posted speeds" : $"{read} with posted speeds ({bad} unusable)";
    }
}
