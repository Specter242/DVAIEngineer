using System.Collections.Generic;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    /// <summary>Drafts an assignment until the player expressly starts duty.</summary>
    internal static class DepotSheet
    {
        private static TrainCar loco;
        private static List<Yard> yards;
        private static int home, partner;
        private static DepotWork permissions;
        internal static bool Showing => loco != null && loco == TabletUi.Chosen;

        internal static void Open(TrainCar engine)
        {
            if (engine == null || Host.Network == null)
                return;
            yards = Dispatch.Yards(Host.Network, Dispatch.MapPosition(engine));
            if (yards.Count == 0)
            {
                TabletUi.Said("No named yards are available.");
                return;
            }
            loco = engine;
            var policy = Host.SessionFor(engine, false)?.Depot;
            home = Mathf.Max(0, yards.FindIndex(y => y.Id == policy?.Home));
            partner = yards.FindIndex(y => y.Id == policy?.Partner);
            permissions = policy?.Permissions ?? DepotWork.None;
        }

        internal static void Close()
        {
            loco = null;
            yards = null;
        }

        internal static void Draw()
        {
            var session = Host.SessionFor(loco, false);
            var active = session?.Depot != null;
            Box(new Rect(12, 90, W - 24, 750), Panel);
            Label(new Rect(32, 104, 760, 68), $"Depot duty · {loco.ID}", Big);
            if (Button(new Rect(W - 224, 104, 192, 68), "Back", Plate))
                TabletUi.Go(TabletTab.Map);
            Label(new Rect(32, 180, W - 64, 86), active
                ? $"{session.Depot.Territory} · {session.DepotStatus}. End duty to change the territory or permissions."
                : "An idle crew takes one job at a time from booklets you already hold. It cannot buy or accept new work.", Text);
            PickYard(272, "Home yard", ref home, false, active);
            PickYard(356, "Second yard", ref partner, true, active);
            Label(new Rect(32, 450, W - 64, 48), "PERMITTED WORK", Section);
            Toggle(32, "Shunting", DepotWork.Shunting, active);
            Toggle(376, "Interchange", DepotWork.Interchange, active);
            Toggle(720, "Freight", DepotWork.Freight, active);
            Label(new Rect(32, 596, W - 64, 110),
                "Shunting includes local contract moves. Freight runs between the two yards. WI and NEI moves need interchange permission. Routes may pass through other yards.", SoftText);
            if (active)
            {
                if (Button(new Rect(32, 732, W - 64, 80), "End duty after current orders", Plate))
                {
                    session.EndDepot();
                    TabletUi.Said($"{loco.ID}: no further depot jobs.");
                    TabletUi.Go(TabletTab.Engineers);
                }
            }
            else if (Button(new Rect(32, 732, W - 64, 80), "Start depot duty for this session", Primary,
                permissions != DepotWork.None && home != partner))
            {
                var policy = new DepotPolicy(yards[home].Id, partner < 0 ? null : yards[partner].Id, permissions);
                var crew = Host.SessionFor(loco, true);
                var error = crew == null ? "Only the host can start depot duty." : crew.ArmDepot(policy);
                TabletUi.Said(error ?? $"{loco.ID}: depot duty in {policy.Territory}.");
                if (error == null)
                    TabletUi.Go(TabletTab.Engineers);
                Changed();
            }
        }

        private static void PickYard(float y, string label, ref int index, bool optional, bool active)
        {
            Label(new Rect(32, y, 302, 72), label, Text);
            var low = optional ? -1 : 0;
            var left = Button(new Rect(352, y, 104, 72), "◀", Plate, !active);
            Label(new Rect(480, y, 444, 72), index < 0 ? "None" : yards[index].Id, Centered(Big));
            var right = Button(new Rect(944, y, 104, 72), "▶", Plate, !active);
            if (left || right)
            {
                index += left ? -1 : 1;
                if (index < low)
                    index = yards.Count - 1;
                if (index >= yards.Count)
                    index = low;
                Changed();
            }
        }

        private static void Toggle(float x, string label, DepotWork bit, bool active)
        {
            var on = (permissions & bit) != 0;
            if (Button(new Rect(x, 504, 328, 78), $"{label} · {(on ? "On" : "Off")}", on ? PlateOn : Plate, !active))
            {
                permissions ^= bit;
                Changed();
            }
        }
    }
}
