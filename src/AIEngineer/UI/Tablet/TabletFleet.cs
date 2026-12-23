using System;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    /// <summary>Optional fleet sheet on the Engineers page. Rows are only built while open.</summary>
    internal static class TabletFleet
    {
        private const int Rows = 6;
        private static int from;
        private static FleetState? filter;
#if !PUBLIC_RELEASE
        internal static int FirstRow => from;
#endif
        internal static bool Visible { get; private set; }

        internal static void Close() => Visible = false;

        internal static void Reset()
        {
            Close();
            filter = null;
            from = 0;
        }

        internal static float DrawToggle(Rect strip)
        {
            if (TabletUi.Page != TabletTab.Engineers || TabletUi.Sorting != null)
                return 0;
            var alerts = 0;
            var crews = Host.Sessions;
            for (var i = 0; i < crews.Count; i++)
            {
                var s = crews[i];
                if (s.Loco != null && s.Engineer.Mode != EngineerMode.Off && s.Fleet.NeedsAttention)
                    alerts++;
            }
            var label = Visible ? "Crews" : alerts == 0 ? "Fleet" : Tint($"Fleet · {alerts} alert{(alerts == 1 ? "" : "s")}", Alarm);
            if (Button(new Rect(strip.xMax - 318, strip.y, 180, strip.height), label, Visible ? PlateOn : Plate))
            {
                TabletPages.CloseHistory();
                TabletSaved.Close();
                Visible = !Visible;
                if (Visible)
                {
                    filter = null;
                    from = 0;
                }
                Changed();
            }
            return 188;
        }

        private static void Filter(float x, float width, FleetState? state, string label)
        {
            if (Button(new Rect(x, 84, width, 64), label, filter == state ? PlateOn : Plate))
            {
                filter = state;
                from = 0;
                Changed();
            }
        }

        private static FleetState StateOf(Session s)
        {
            if (s == null || s.Engineer.Mode == EngineerMode.Off)
                return FleetState.Available;
            if (s.Engineer.Mode == EngineerMode.Helper)
                return FleetState.Running;
            if (s.Fleet.NeedsAttention)
                return FleetState.Attention;
            return s.Paused ? FleetState.Waiting : s.Fleet.State;
        }

        internal static void Draw()
        {
            Filter(12, 112, null, "All");
            Filter(132, 196, FleetState.Running, "Running");
            Filter(336, 196, FleetState.Waiting, "Waiting");
            Filter(540, 208, FleetState.Available, "Available");
            Filter(756, 312, FleetState.Attention, "Needs attention");

            var locos = TabletUi.Engineers;
            var matches = 0;
            for (var i = 0; i < locos.Count; i++)
            {
                var loco = locos[i];
                if (loco == null)
                    continue;
                var s = Host.SessionFor(loco, false);
                var state = StateOf(s);
                if (filter.HasValue && state != filter.Value)
                    continue;
                var row = matches++ - from;
                if (row < 0 || row >= Rows)
                    continue;
                var y = 156 + row * 101;
                var selected = TabletUi.Chosen == loco;
                var alert = state == FleetState.Attention;
                var wait = state == FleetState.Waiting;
                var incident = alert && s.Fleet.HasIncident;
                var color = alert ? Alarm : wait ? Wait : state == FleetState.Running ? Ok : Dim;
                Box(new Rect(12, y, W - 24, 93), selected ? CardOn : Card);
                Lamp(26, y + 17, 18, color);
                Label(new Rect(52, y + 3, 140, 43), loco.ID, Big);
                Label(new Rect(26, y + 46, 170, 42), Dispatch.Where(loco), SoftText);
                var detail = incident ? s.Fleet.Incident
                    : s?.Fleet.NeedsOperator == true && s.Jobs != null ? s.Jobs.Status
                    : alert || wait ? s.Engineer.Status
                    : state == FleetState.Available ? "Available" : TabletUi.Status(loco);
                var title = s == null || s.Engineer.Mode == EngineerMode.Off ? "No engineer"
                    : s.Engineer.Mode == EngineerMode.Road ? "Road"
                    : s.Engineer.Mode == EngineerMode.Yard ? "Yard move"
                    : state == FleetState.Available ? "Standing by" : TabletUi.Short(loco);
                Label(new Rect(202, y + 2, 408, 42), title, Brass2Text);
                Label(new Rect(202, y + 43, 548, 48), alert || wait ? Tint(detail, color) : detail, Small);
                var extra = alert || wait ? Elapsed(s.Fleet.Elapsed(Time.time)) : state == FleetState.Running ? Eta(s) : "";
                Label(new Rect(616, y + 2, 134, 42), extra, SoftText);
                if (Button(new Rect(764, y + 12, 138, 68), incident ? "Review" : "Details", Plate))
                {
                    if (incident)
                    {
                        TabletUi.Said($"{loco.ID}: {s.Fleet.Incident}");
                        s.Fleet.Acknowledge();
                    }
                    Close();
                    TabletUi.Choose(loco);
                    Changed();
                }
                if (Button(new Rect(910, y + 12, 146, 68), "Map", Plate))
                {
                    TabletUi.Chosen = loco;
                    TabletMap.ShowChosenNext();
                    TabletUi.Go(TabletTab.Map);
                }
            }
            if (from >= matches && from > 0)
            {
                from = Math.Max(0, matches - 1) / Rows * Rows;
                Changed();
            }
            if (matches == 0)
                Label(new Rect(32, 184, W - 64, 70), "No locomotives match this filter.", SoftText);
            if (Button(new Rect(12, 772, 162, 64), "Previous", Plate, from > 0))
            {
                from -= Rows;
                Changed();
            }
            var count = matches == 0 ? "0 locomotives" : $"{from + 1}–{Math.Min(matches, from + Rows)} of {matches}";
            Label(new Rect(186, 772, W - 372, 64), count, Centered(SoftText));
            if (Button(new Rect(W - 174, 772, 162, 64), "Next", Plate, from + Rows < matches))
            {
                from += Rows;
                Changed();
            }
        }

        private static string Elapsed(double seconds)
        {
            var total = (int)seconds;
            return total < 3600 ? $"{total / 60}:{total % 60:00}" : $"{total / 3600}h {total / 60 % 60}m";
        }

        internal static string Eta(Session crew)
        {
            if (crew == null || !crew.HasState || Host.World == null)
                return "";
            var eta = JourneyEstimate.For(Host.World.Graph, crew.Engineer, crew.State);
            if (eta.Delayed)
                return "Pending";
            if (eta.Available)
                return $"~{Math.Max(1, (int)Math.Ceiling(eta.Seconds / 60))} min";
            return "";
        }
    }
}
