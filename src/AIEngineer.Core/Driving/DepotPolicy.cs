using System;
using System.Collections.Generic;

namespace AIEngineer.Core.Driving
{
    [Flags]
    public enum DepotWork { None = 0, Shunting = 1, Interchange = 2, Freight = 4 }

    /// <summary>Territory applies to the job's endpoints, not the route used to connect them.</summary>
    public sealed class DepotPolicy
    {
        public string Home { get; }
        public string Partner { get; }
        public DepotWork Permissions { get; }
        public string Territory => Partner == null ? Home : $"{Home} / {Partner}";

        public DepotPolicy(string home, string partner, DepotWork permissions)
        {
            if (string.IsNullOrWhiteSpace(home))
                throw new ArgumentException("Choose a home yard.", nameof(home));
            Home = home;
            Partner = string.IsNullOrWhiteSpace(partner) || partner == home ? null : partner;
            Permissions = permissions;
        }

        public bool Includes(string yard) => yard != null && (yard == Home || yard == Partner);

        // A Railroad Contracts transport within a single station is local work.
        // A movement into or out of WI/NEI always requires interchange permission.
        public bool Allows(IReadOnlyList<string> yards, bool shuntingJob, bool interchange)
        {
            if (yards == null || yards.Count < 2)
                return false;
            var home = false;
            var away = false;
            for (var i = 0; i < yards.Count; i++)
            {
                var yard = yards[i];
                if (!Includes(yard))
                    return false;
                home |= yard == Home;
                away |= yard != Home;
            }
            if (!home)
                return false;
            var required = interchange ? DepotWork.Interchange : away ? DepotWork.Freight : DepotWork.Shunting;
            if (shuntingJob)
                required |= DepotWork.Shunting;
            return (Permissions & required) == required;
        }

        /// <summary>Only freight tracks and known Interchange Yards layouts qualify.</summary>
        public static string Yard(string fullId, out bool interchange)
        {
            interchange = false;
            if (string.IsNullOrWhiteSpace(fullId))
                return null;
            var p = fullId.Split('-');
            if (p.Length != 4 || string.IsNullOrWhiteSpace(p[0]) || string.IsNullOrWhiteSpace(p[1])
                || string.IsNullOrWhiteSpace(p[2]) || p[0] == "#Y" || p[1] == "#S")
                return null;
            switch (p[3])
            {
                case "S": case "L": case "I": case "O": case "M": return p[0];
                case "X":
                    var code = p[1] == "WI" || p[1] == "NEI" ? p[1] : p[0];
                    interchange = code == "WI" || code == "NEI";
                    return interchange ? code : null;
                default: return null;
            }
        }
    }

    /// <summary>Shared by all crews in one world. A stopped assignment, manual or
    /// automatic, stays manual until its booklet leaves the player's active jobs.</summary>
    public sealed class DepotClaims
    {
        private readonly HashSet<string> reserved = new HashSet<string>(StringComparer.Ordinal);

        public void Retain(ISet<string> accepted) => reserved.RemoveWhere(id => !accepted.Contains(id));

        public bool TryReserve(string id, bool accepted, bool alreadyAssigned)
            => accepted && !alreadyAssigned && !string.IsNullOrWhiteSpace(id) && reserved.Add(id);

        public void KeepManual(IEnumerable<string> current, IEnumerable<string> queued)
        {
            reserved.UnionWith(current);
            reserved.UnionWith(queued);
        }

        public void Rejected(string id) => reserved.Remove(id);
    }
}
