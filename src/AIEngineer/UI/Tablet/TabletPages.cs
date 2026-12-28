using System;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using DV.Logic.Job;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    /// <summary>
    /// The tablet's Engineers and Jobs pages. Engineers: a card for each
    /// engineer, what it is doing, its orders (each with ✕), and Give
    /// orders, Stop now, Hand back. Jobs: the jobs the player holds as bills
    /// to tick, what the ticked ones are, and Add to the queue or Do it now
    /// for the chosen loco. One engine per page. Bills page separately.
    /// </summary>
    internal static class TabletPages
    {
        private const float Top = 84, PageH = 924 - 84 - 80;

        private static readonly Color CheckBorder = Hex("8a7a5f");
        private static readonly Color CheckFill = Hex("f7f1e2");
        private static readonly Color CheckMark = Hex("3b2f1c");
        private static readonly Color BillBlocked = Hex("7e2f1b");

        private static TrainCar historyLoco;
        private static int historyFrom;
        private static bool preview;
#if !PUBLIC_RELEASE
        internal static bool PreviewVisible => preview;
#endif
        private static int previewFrom;

        internal static void ClosePreview()
        {
            preview = false;
            previewFrom = 0;
            JobPreview.Clear();
        }
        private static int billsFrom;
        private static int sortFrom;
        private static SortMode sortMode = SortMode.ByDestination;
        private static readonly List<JobView> views = new List<JobView>();
        private static readonly HashSet<string> ticked = new HashSet<string>();
        private static int movement, carPage;
        private static float nextJobs;
#if !PUBLIC_RELEASE
        /// <summary>Where each steam loco's Fire button was last drawn (the self-test's).</summary>
        internal static readonly Dictionary<TrainCar, Rect> FireButtons = new Dictionary<TrainCar, Rect>();

        internal static readonly Dictionary<TrainCar, Rect> HoldButtons = new Dictionary<TrainCar, Rect>();

        /// <summary>The loco the "Give orders to the loco you're on" button was last drawn for, and where (the self-test's).</summary>
        internal static TrainCar OnButtonFor;
        internal static Rect OnButton;

        /// <summary>Where each loco's card was last drawn (the self-test's).</summary>
        internal static readonly Dictionary<TrainCar, Rect> Cards = new Dictionary<TrainCar, Rect>();
#endif

        /// <summary>Clears cached job views, selections, and paging when the world unloads.</summary>
        public static void ResetForUnload()
        {
            historyLoco = null;
            TabletFleet.Reset();
            TabletSaved.Close();
            TabletService.Close();
            ClosePreview();
            billsFrom = 0;
            movement = carPage = 0;
            sortFrom = 0;
            sortMode = SortMode.ByDestination;
            ResetSortPreview();
            views.Clear();
            ticked.Clear();
            nextJobs = 0f;
#if !PUBLIC_RELEASE
            FireButtons.Clear();
            HoldButtons.Clear();
            Cards.Clear();
            OnButtonFor = null;
            OnButton = default;
#endif
        }

        public static void ResetSortPreview()
        {
            SortRun.ResetForUnload();
        }

        // ---- The conductor ----

        /// <summary>The player's conductor: its plan and Execute, then what it is calling.</summary>
        public static void Conductor()
        {
            var r = new Rect(12, Top, W - 24, PageH);
            Box(r, TabletSkin.Card);
            var x = r.x + 24;
            var width = r.width - 48;
            var session = ConductorDesk.Current;
            var c = session?.Conductor;
            if (c == null)
            {
                Label(new Rect(x, r.y + 20, width, 50), "Conductor", Big);
                Label(new Rect(x, r.y + 80, width, 200),
                    "You drive; your conductor plans the route and lines the switches ahead of the train. Aboard your train, press a track on the map and choose Conductor. Nothing is touched until you press Execute.", Text);
                if (Button(new Rect(x, r.y + 300, 300, 80), "Open the map", Primary))
                    TabletUi.Go(TabletTab.Map);
                return;
            }
            var label = c.Destination?.Label ?? "the destination";
            Label(new Rect(x, r.y + 20, width, 50), $"{session.Name} to {label}", Big);
            var buttons = r.yMax - 104;
            switch (c.State)
            {
                case ConductorState.Planned:
                    PlannedRoute(session, c, new Rect(x, r.y + 84, width, buttons - r.y - 100));
                    if (Button(new Rect(x, buttons, 320, 80), "Execute", Primary))
                    {
                        TabletUi.Said(ConductorDesk.Execute());
                        Changed();
                    }
                    if (Button(new Rect(x + 332, buttons, 240, 80), "See the map", Plate))
                        TabletUi.Go(TabletTab.Map);
                    if (Button(new Rect(x + 584, buttons, 200, 80), "Cancel", Plate))
                    {
                        ConductorDesk.StandDown();
                        TabletUi.Said("Conductor: plan dropped");
                        Changed();
                    }
                    break;
                case ConductorState.Executing:
                    Label(new Rect(x, r.y + 90, width, 130), Tint($"<size=44>{ConductorDesk.Say(c, c.Call)}</size>", ColorOf(c.Call.Level)), Big);
                    if (c.NextCall.Kind != ConductorCallKind.None)
                        Label(new Rect(x, r.y + 230, width, 60), $"Then: {ConductorDesk.Say(c, c.NextCall)}", Text);
                    Label(new Rect(x, r.y + 300, width, 50), Tint($"{ConductorCall.Far(c.Remaining)} to go · {Count(c.SwitchesThrown, "switch", "switches")} lined", Soft), Text);
                    if (Button(new Rect(x, buttons, 240, 80), "See the map", Plate))
                        TabletUi.Go(TabletTab.Map);
                    if (Button(new Rect(x + 252, buttons, 260, 80), "Stand down", Plate))
                    {
                        ConductorDesk.StandDown();
                        TabletUi.Said("Conductor stood down; the switches are as they lie");
                        Changed();
                    }
                    break;
                default:
                    Label(new Rect(x, r.y + 90, width, 130), Tint($"<size=44>{ConductorDesk.Say(c, c.Call)}</size>", Ok), Big);
                    Label(new Rect(x, r.y + 230, width, 50), Tint($"{Count(c.SwitchesThrown, "switch", "switches")} lined", Soft), Text);
                    if (Button(new Rect(x, buttons, 240, 80), "Done", Primary))
                    {
                        ConductorDesk.StandDown();
                        Changed();
                    }
                    break;
            }
        }

        private static void PlannedRoute(Session session, Conductor c, Rect r)
        {
            var route = c.Route;
            if (route == null)
                return;
            var state = session.Read();
            var first = route.Legs[0].Leader;
            var leads = !state.LightEngine
                ? first == state.LocoEnd ? "The loco leads" : "The cars lead"
                : first == state.LocoFront ? "Front first" : "Back first";
            var y = r.y;
            void Row(string text, Look look)
            {
                Label(new Rect(r.x, y, r.width, 50), text, look);
                y += 56;
            }
            Row($"{ConductorCall.Far(route.Length)}, {Count(route.Reversals, "reversal", "reversals")}", Text);
            Row($"{leads} from here", Text);
            Row($"{Count(c.SwitchesToThrow, "switch", "switches")} to throw", Text);
            if (c.PlanNote != null)
                Row(Tint(c.PlanNote, Wait), Text);
            if (c.Call.Kind == ConductorCallKind.NewRoute || c.Call.Kind == ConductorCallKind.NoRoute)
                Row(Tint(ConductorDesk.Say(c, c.Call), Wait), Text);
            Row(Tint("Nothing has been touched yet.", Soft), Text);
        }

        private static Color ColorOf(ConductorCallLevel level) =>
            level == ConductorCallLevel.Stop ? Alarm : level == ConductorCallLevel.Do ? Wait : Cream;

        private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

        // ---- Engineers ----

        public static void Engineers(World world)
        {
#if !PUBLIC_RELEASE
            Cards.Clear();
            FireButtons.Clear();
            HoldButtons.Clear();
            OnButtonFor = null;
#endif
            if (TabletService.Draw(world))
                return;
            if (TabletSaved.Visible)
            {
                TabletSaved.Draw();
                return;
            }
            if (historyLoco != null)
            {
                var crew = Host.SessionFor(historyLoco, false);
                if (crew != null)
                {
                    ShowHistory(crew);
                    return;
                }
                historyLoco = null;
            }
            if (TabletFleet.Visible)
            {
                TabletFleet.Draw();
                return;
            }
            var list = TabletUi.Engineers;
            if (list.Count == 0)
            {
                Box(new Rect(12, Top, W - 24, PageH), TabletSkin.Card);
                Label(new Rect(32, Top + 20, W - 64, 200), "No engineers yet. Your own locos (bought, or from the garage) show here; an order gives one an engineer. Get on a loco and press Give orders to give it one.", Empty);
                var mine = Host.LocoOf(PlayerManager.Car);
                if (mine != null && Button(new Rect(32, Top + 230, 420, 80), $"Give orders to {mine.ID}", Primary))
                {
                    TabletUi.Chosen = mine;
                    Host.SessionFor(mine, true);
                    TabletUi.Go(TabletTab.Map);
                }
                return;
            }
            // The loco the player is on, at hand whatever else is listed (unless it is the one
            // orders are for already: its card is lit, with its own Give orders).
            var top = Top;
            var pageH = PageH;
            var on = TabletUi.LeadOf(PlayerManager.Car);
            if (on != null && on != TabletUi.Chosen)
            {
#if !PUBLIC_RELEASE
                OnButtonFor = on;
                OnButton = new Rect(12, Top, W - 24, 64);
#endif
                if (Button(new Rect(12, Top, W - 24, 64), $"Give orders to {on.ID}, the loco you're on", Primary))
                {
                    TabletUi.Chosen = on;
                    TabletMap.ShowChosenNext();
                    TabletUi.Go(TabletTab.Map);
                }
                top += 72;
                pageH -= 72;
            }
            // Follow the locomotive through roster changes and fleet/hotbar selections.
            var index = 0;
            for (var i = 0; i < list.Count; i++)
                if (list[i] == TabletUi.Chosen)
                {
                    index = i;
                    break;
                }
            if (list.Count > 1)
            {
                if (Button(new Rect(12, top, 200, 64), "Previous", Plate, index > 0))
                    TabletUi.Choose(list[index - 1]);
                Label(new Rect(220, top, W - 440, 64), $"{list[index].ID}   {index + 1} / {list.Count}", Centered(SoftText));
                if (Button(new Rect(W - 212, top, 200, 64), "Next", Plate, index + 1 < list.Count))
                    TabletUi.Choose(list[index + 1]);
                top += 72;
                pageH -= 72;
            }
            EngineerCard(world, list[index], new Rect(12, top, W - 24, pageH));
        }

#if !PUBLIC_RELEASE
        internal static bool ShowingHistoryForTest(TrainCar loco) => historyLoco == loco;
#endif
        public static void CloseHistory() => historyLoco = null;

        private static void MeetButton(Session crew, float x, float width, MeetPreference preference)
        {
            var active = crew.Engineer.MeetPreference == preference;
            if (Button(new Rect(x, Top + 79, width, 62), preference.ToString(), active ? PlateOn : Plate,
                MultiplayerGate.MayDriveLoco(crew.Loco) && crew.Engineer.Mode == EngineerMode.Waypoints))
            {
                crew.Engineer.MeetPreference = preference;
                crew.RecordEvent($"Meet preference: {preference}");
                TabletUi.Said($"{crew.Name}: {preference} for future meets. All signals and switch checks still apply.");
                Changed();
            }
        }

        private static void ShowHistory(Session crew)
        {
            const int rows = 8;
            var count = crew.HistoryCount;
            historyFrom = Mathf.Clamp(historyFrom, 0, Math.Max(0, count - 1));
            if (Button(new Rect(12, Top, 176, 68), "Back", Plate))
            {
                CloseHistory();
                Changed();
            }
            Label(new Rect(212, Top, 580, 68), $"{crew.Name} · Activity log", Big);
            if (Button(new Rect(W - 252, Top, 240, 68), "Copy report", Plate))
            {
                try
                {
                    GUIUtility.systemCopyBuffer = crew.HistoryReport();
                    TabletUi.Said($"{crew.Name}: report copied to clipboard");
                }
                catch (Exception)
                {
                    TabletUi.Said("Clipboard unavailable");
                }
                Changed();
            }
            var siding = crew.Engineer.ReservedSiding;
            var line = "Meet preference";
            if (siding.HasValue && Host.Network != null)
                line = $"Reserved: {Host.Network.Describe(siding.Value)} #{siding.Value}";
            Label(new Rect(24, Top + 79, 498, 62), line, Small);
            MeetButton(crew, 528, 156, MeetPreference.Auto);
            MeetButton(crew, 692, 208, MeetPreference.Priority);
            MeetButton(crew, 908, 160, MeetPreference.Yield);
            Box(new Rect(12, Top + 150, W - 24, 518), Well);
            for (int i = 0; i < rows && historyFrom + i < count; i++)
                Label(new Rect(28, Top + 154 + i * 64, W - 56, 62), crew.HistoryLine(historyFrom + i), Small);
            if (count == 0)
                Label(new Rect(28, Top + 164, W - 56, 62), "No activity this session.", SoftText);
            var y = Top + PageH - 76;
            if (Button(new Rect(12, y, 170, 64), "Newer", Plate, historyFrom > 0))
            {
                historyFrom -= rows;
                Changed();
            }
            Label(new Rect(198, y, W - 396, 64), count == 0 ? "" : $"Session time · {historyFrom + 1}–{Math.Min(count, historyFrom + rows)} of {count}", Centered(SoftText));
            if (Button(new Rect(W - 182, y, 170, 64), "Older", Plate, historyFrom + rows < count))
            {
                historyFrom += rows;
                Changed();
            }
        }

        private static void EngineerCard(World world, TrainCar loco, Rect r)
        {
#if !PUBLIC_RELEASE
            Cards[loco] = r;
#endif
            var on = loco == TabletUi.Chosen;
            Box(r, on ? CardOn : TabletSkin.Card);
            var s = Host.SessionFor(loco, false);
            var engineer = s != null && s.Engineer.Mode != EngineerMode.Off;
            Lamp(r.x + 16, r.y + 33, 18, TabletUi.LampOf(loco));
            Label(new Rect(r.x + 44, r.y + 10, 150, 64), $"<b>{loco.ID}</b>", Big);
            var cars = TabletUi.CarsOf(loco);
            var where = $"{Dispatch.TypeName(loco)} on {Dispatch.Where(loco)}{(cars > 0 ? $", {cars} car{(cars == 1 ? "" : "s")}" : ", running light")}";
            var bx = r.xMax - 12;
            bx -= 170;
            if (Button(new Rect(bx, r.y + 10, 170, 64), "Hand back", Plate, engineer))
            {
                TabletUi.Said($"{loco.ID}: handed back to you");
                s.Stop(secure: true);
                Changed();
            }
            bx -= 188;
            if (Button(new Rect(bx, r.y + 10, 180, 64), s?.Helper != null ? "Stop helping" : TabletUi.StopLabel, Plate, engineer))
            {
                TabletUi.StopNow(s);
                Changed();
            }
            bx -= 208;
            if (Button(new Rect(bx, r.y + 10, 200, 64), "Give orders", on ? PlateOn : Plate))
            {
                TabletUi.Chosen = loco;
                TabletMap.ShowChosenNext();
                TabletUi.Go(TabletTab.Map);
            }
            if (s != null)
            {
                bx -= 96;
                if (Button(new Rect(bx, r.y + 10, 88, 64), "Log", Plate))
                {
                    historyLoco = loco;
                    historyFrom = 0;
                    Changed();
                }
            }
            Label(new Rect(r.x + 200, r.y + 10, bx - r.x - 208, 64), where, SoftText);
            // Any drivable loco coupled in the train the player drives (not already in MU) can help it, worked by the whistle/horn.
            var lead = TabletUi.LeadOf(PlayerManager.Car);
            var helping = s?.Helper != null;
            var canHelp = helping || Session.CanOfferHelper(loco, lead);
            // The steam loco's fire: the engineer's crew, or the player's.
            var steam = s != null ? s.Steam != null : DV.ThingTypes.CarTypes.IsSteamLocomotive(loco.carLivery);
            var buttons = 300f + (canHelp ? 158 : 0);
            if (steam)
            {
                buttons += 158;
                var youFire = s?.Steam != null ? s.Steam.PlayerFires : Main.Settings.PlayerFiresNewEngineers;
                var fire = new Rect(r.xMax - 12 - buttons + 8, r.y + 82, 150, 56);
#if !PUBLIC_RELEASE
                FireButtons[loco] = fire;
#endif
                if (Button(fire, youFire ? "Fire: you" : "Fire: crew", youFire ? PlateOn : Plate))
                {
                    var crew = Host.SessionFor(loco, true)?.Steam;
                    if (crew != null)
                    {
                        crew.PlayerFires = !youFire;
                        TabletUi.Said(crew.PlayerFires ? $"{loco.ID}: you're firing; the engineer leaves the fire and the water to you" : $"{loco.ID}: the crew fires it");
                    }
                    Changed();
                }
            }
            if (engineer && !helping)
            {
                buttons += 148;
                var hold = new Rect(r.xMax - 12 - buttons + 8, r.y + 82, 140, 56);
#if !PUBLIC_RELEASE
                HoldButtons[loco] = hold;
#endif
                var paused = s.Paused;
                if (Button(hold, paused ? "Resume" : "Hold", paused ? PlateOn : Plate, paused || s.CanPause))
                {
                    var reason = paused ? s.Resume() : s.Pause();
                    TabletUi.Said($"{loco.ID}: {reason ?? (paused ? "resuming" : "holding, orders kept")}");
                    Changed();
                }
            }
            Label(new Rect(r.x + 16, r.y + 80, r.width - 32 - buttons, 36), TabletUi.Status(loco), Text);
            if (canHelp && Button(new Rect(r.xMax - 12 - 160 - 8 - 120 - 8 - 150, r.y + 82, 150, 56), helping ? "Helping" : "Helper", helping ? PlateOn : Plate))
            {
                if (helping)
                {
                    s.Stop(secure: true);
                    TabletUi.Said($"{loco.ID}: stopped helping, shut off and braked");
                }
                else
                {
                    var session = Host.SessionFor(loco, true);
                    var why = session?.SetHelper(lead);
                    TabletUi.Said(why == null ? $"{loco.ID}: helping {lead.ID}: two long to go, one short to stop, three short to back up" : $"{loco.ID}: can't help: {why}");
                }
                Changed();
            }
            // The nearest station with what it runs on, or that repairs it; loco end first.
            if (Button(new Rect(r.xMax - 12 - 160, r.y + 82, 160, 56), "Service", Plate))
            {
                TabletService.Open(loco);
                Changed();
            }
            if (Button(new Rect(r.xMax - 12 - 160 - 8 - 120, r.y + 82, 120, 56), "Fuel", Plate))
            {
                TabletUi.Service(loco, world, true);
                Changed();
            }
            var route = s?.Engineer.Route;
            var line = s?.Jobs != null ? $"{s.Jobs.Ids}: planned together"
                : s?.Sort != null ? s.Sort.Summary
                : route != null ? $"Route {route.Length:F0} m, {route.Reversals} reversal{(route.Reversals == 1 ? "" : "s")}" : "";
            var eta = TabletFleet.Eta(s);
            if (eta.Length != 0)
                line = $"ETA {eta}" + (line.Length == 0 ? "" : " · " + line);
            Label(new Rect(r.x + 16, r.y + 116, r.width - 32 - buttons, 30), line, Brass2Text);
            var well = new Rect(r.x + 12, r.y + 146, r.width - 24, r.height - 158);
            Box(well, Well);
            var queue = s?.Engineer.Queue;
            if (queue == null || queue.Count == 0)
            {
                Label(new Rect(well.x + 14, well.y + 4, well.width - 28, 50), s?.Paused == true ? "On hold. Resume to continue." : engineer ? "No orders. It waits where it is." : "No engineer yet: an order puts one on.", SoftText);
                return;
            }
            var rows = Mathf.Max(1, (int)(well.height / 58));
            for (var i = 0; i < Math.Min(rows, queue.Count); i++)
            {
                var row = new Rect(well.x, well.y + i * 58, well.width, 58);
                var wp = queue[i];
                var more = i == rows - 1 && queue.Count > rows ? Tint($"  (+{queue.Count - rows} more)", Soft) : "";
                Label(new Rect(row.x + 8, row.y, 36, 58), Tint((i + 1).ToString(), i == 0 ? Brass2 : Soft), Text);
                var release = i == 0 && wp.WaitCondition != null && wp.WaitCondition.Kind != WaitKind.Duration
                    && (s.Engineer.Reason == EngineerReason.ScheduledWait || s.Engineer.Reason == EngineerReason.WaitImpossible);
                Label(new Rect(row.x + 48, row.y, row.width - 48 - 72 - (release ? 144 : 0), 58), $"{TabletUi.Verb(wp)} {wp.Label}{more}", Text);
                if (release && Button(new Rect(row.xMax - 210, row.y + 2, 136, 54), "Release", Plate))
                {
                    wp.WaitCondition.Release();
                    Host.Wake(s);
                    TabletUi.Said($"{loco.ID}: wait released");
                    Changed();
                }
                var index = i;
                if (Button(new Rect(row.xMax - 66, row.y + 2, 62, 54), "✕", Plate))
                {
                    s.RemoveOrder(index);
                    TabletUi.Said($"{loco.ID}: order {index + 1} removed");
                    Changed();
                }
            }
        }

        // ---- The inventory icon's page ----

        /// <summary>
        /// The Engineers page with example engineers, laid out as
        /// <see cref="EngineerCard"/> lays out theirs, from no world: for the
        /// tablet's inventory icon (Held/EngineerTabletBody). Its plates press
        /// nothing.
        /// </summary>
        internal static void SampleEngineers()
        {
            var cards = new[]
            {
                (Id: "L-042", Lamp: Ok, On: true, Where: "DE6 on Food Factory, 6 cars", Status: "Driving to FF-C-3, 38 km/h",
                    Line: "Route 2140 m, 1 reversal", Orders: new[] { "Drive to FF-C-3", "Uncouple 6 cars" }),
                (Id: "L-117", Lamp: Wait, On: false, Where: "S282 on Harbor, running light", Status: "Waiting at HB-B-2",
                    Line: "", Orders: new[] { "Couple at HB-B-5" }),
                (Id: "L-208", Lamp: Ok, On: false, Where: "DM3 on City South, 3 cars", Status: "Shunting to CS-A-1",
                    Line: "Route 640 m, 2 reversals", Orders: new[] { "Drive to CS-A-1" }),
            };
            const float minCard = 236;
            var per = Mathf.Max(1, Mathf.Min(cards.Length, (int)((PageH + 8) / (minCard + 8))));
            var height = (PageH - 8 * (per - 1)) / per;
            for (var i = 0; i < per; i++)
            {
                var c = cards[i];
                var r = new Rect(12, Top + i * (height + 8), W - 24, height);
                Box(r, c.On ? CardOn : TabletSkin.Card);
                Lamp(r.x + 16, r.y + 33, 18, c.Lamp);
                Label(new Rect(r.x + 44, r.y + 10, 150, 64), $"<b>{c.Id}</b>", Big);
                var bx = r.xMax - 12 - 170;
                Button(new Rect(bx, r.y + 10, 170, 64), "Hand back", Plate);
                bx -= 188;
                Button(new Rect(bx, r.y + 10, 180, 64), TabletUi.StopLabel, Plate);
                bx -= 208;
                Button(new Rect(bx, r.y + 10, 200, 64), "Give orders", c.On ? PlateOn : Plate);
                Label(new Rect(r.x + 200, r.y + 10, bx - r.x - 208, 64), c.Where, SoftText);
                const float buttons = 300f + 148;
                Button(new Rect(r.xMax - 12 - buttons + 8, r.y + 82, 140, 56), "Hold", Plate);
                Label(new Rect(r.x + 16, r.y + 80, r.width - 32 - buttons, 36), c.Status, Text);
                Button(new Rect(r.xMax - 12 - 160, r.y + 82, 160, 56), "Service", Plate);
                Button(new Rect(r.xMax - 12 - 160 - 8 - 120, r.y + 82, 120, 56), "Fuel", Plate);
                Label(new Rect(r.x + 16, r.y + 116, r.width - 32 - buttons, 30), c.Line, Brass2Text);
                var well = new Rect(r.x + 12, r.y + 146, r.width - 24, r.height - 158);
                Box(well, Well);
                var rows = Mathf.Max(1, (int)(well.height / 58));
                for (var k = 0; k < Math.Min(rows, c.Orders.Length); k++)
                {
                    var row = new Rect(well.x, well.y + k * 58, well.width, 58);
                    Label(new Rect(row.x + 8, row.y, 36, 58), Tint((k + 1).ToString(), k == 0 ? Brass2 : Soft), Text);
                    Label(new Rect(row.x + 48, row.y, row.width - 48 - 72, 58), c.Orders[k], Text);
                    Button(new Rect(row.xMax - 66, row.y + 2, 62, 54), "✕", Plate);
                }
            }
        }

        // ---- Jobs ----

        public static void Jobs(World world)
        {
            if (Time.unscaledTime >= nextJobs)
            {
                nextJobs = Time.unscaledTime + 1.5f;
                views.Clear();
                foreach (var job in Game.Jobs.Taken())
                {
                    try
                    {
                        views.Add(Game.Jobs.Read(world, job));
                    }
                    catch (Exception e)
                    {
                        Main.Warn($"tablet: couldn't read job {job.ID}: {e.GetType().Name}: {e.Message}");
                    }
                }
                ticked.RemoveWhere(id => !views.Exists(v => v.Id == id));
            }
            var chosen = TabletUi.Chosen;
            var chosenViews = views.Where(v => ticked.Contains(v.Id)).ToList();
            if (preview)
            {
                if (chosen != null && chosenViews.Count > 0)
                {
                    ShowPreview(world, chosen, chosenViews);
                    return;
                }
                ClosePreview();
            }
            Label(new Rect(16, Top, 700, 60), $"JOBS YOU HOLD{(chosen != null ? Tint($"  for {chosen.ID}", Cream) : "")}", Section);
            var session = chosen != null ? Host.SessionFor(chosen, false) : null;
            if (session?.Jobs != null)
                Label(new Rect(560, Top, W - 572, 60), Tint($"Working {session.Jobs.Ids}{(session.Jobs.ThenIds != null ? $", then {session.Jobs.ThenIds}" : "")}", Brass2), Small);
            var listR = new Rect(12, Top + 68, 430, PageH - 68 - 88);
            var planR = new Rect(450, Top + 68, W - 462, PageH - 68 - 88);
            Box(listR, Well);
            Box(planR, Well);
            if (views.Count == 0)
            {
                Label(new Rect(listR.x + 14, listR.y + 10, listR.width - 28, 300), "You hold no jobs. Take some at a station office (their booklets), then hand them over here.", Empty);
            }
            var per = Mathf.Max(1, (int)((listR.height - 12) / 78));
            billsFrom = Mathf.Clamp(billsFrom, 0, Math.Max(0, views.Count - per));
            for (var i = 0; i < per && billsFrom + i < views.Count; i++)
                Bill(views[billsFrom + i], new Rect(listR.x + 6, listR.y + 6 + i * 78, listR.width - 12 - (views.Count > per ? 70 : 0), 72));
            if (views.Count > per)
            {
                if (Button(new Rect(listR.xMax - 66, listR.y + 6, 60, 60), "▲", Plate, billsFrom > 0))
                {
                    billsFrom -= per;
                    Changed();
                }
                if (Button(new Rect(listR.xMax - 66, listR.y + 72, 60, 60), "▼", Plate, billsFrom + per < views.Count))
                {
                    billsFrom += per;
                    Changed();
                }
            }
            if (chosenViews.Count == 0)
            {
                Label(new Rect(planR.x + 14, planR.y + 10, planR.width - 28, 400), "Tick one freight job to drive with a conductor, or choose jobs to hand over. They are planned together: the engineer uncouples what isn't theirs, fetches every job's cars (cars in the way ride along and are put back), and sets each job's cars out on its track, hand brakes on.", Empty);
            }
            else if (chosenViews.Count == 1 && chosenViews[0].Warehouse == null && chosenViews[0].Legs.Count > 0)
                Movement(world, chosenViews[0], planR);
            else
            {
                var y = planR.y + 10;
                foreach (var v in chosenViews)
                {
                    Label(new Rect(planR.x + 14, y, planR.width - 28, 36), $"<b>{v.Id}</b>  {Tint(v.Kind, Soft)}", Text);
                    Label(new Rect(planR.x + 34, y + 34, planR.width - 48, 34), v.Warehouse != null ? "Warehouse · " + v.Warehouse : !v.CanAssign ? Tint($"Can't now: {v.Blocked}", Alarm) : v.Summary, SoftText);
                    y += 76;
                    if (y > planR.yMax - 76)
                        break;
                }
            }
            var foot = Top + PageH - 80;
            var n = chosenViews.Count(v => v.CanAssign);
            Label(new Rect(16, foot, 278, 80), n > 0 ? $"{n} job{(n == 1 ? "" : "s")} ticked" : "Nothing ticked", SoftText);
            if (Button(new Rect(302, foot, 248, 80), "Preview", Plate, chosen != null && chosenViews.Count > 0))
            {
                preview = true;
                Changed();
            }
            var activeSession = chosen != null ? Host.SessionFor(chosen, false) : null;
            if (RestoreSuspended(chosenViews, foot))
                return;
            var can = n > 0 && chosen != null;
            var canQueue = can && activeSession?.Sort == null;
            if (Button(new Rect(W - 12 - 488, foot, 240, 80), "Add to the queue", Plate, canQueue))
                Hand(world, chosenViews, true);
            if (Button(new Rect(W - 12 - 240, foot, 240, 80), "Do it now", Primary, can))
                Hand(world, chosenViews, false);
        }

        private static void ShowPreview(World world, TrainCar loco, List<JobView> selected)
        {
            var plan = JobPreview.Get(world, loco, selected);
            if (Button(new Rect(12, Top, 176, 64), "Back", Plate))
            {
                ClosePreview();
                Changed();
                return;
            }
            Label(new Rect(210, Top, W - 224, 64), $"{loco.ID} · Job preview · {plan.Accepted} of {selected.Count} eligible", Section);
            const int rows = 9;
            var lines = plan.Lines;
            previewFrom = Math.Min(previewFrom, Math.Max(0, lines.Length - 1) / rows * rows);
            Box(new Rect(12, Top + 76, W - 24, 588), Well);
            for (int i = 0; i < rows && previewFrom + i < lines.Length; i++)
                Label(new Rect(28, Top + 82 + i * 64, W - 56, 62), lines[previewFrom + i], Small);
            var foot = Top + PageH - 80;
            if (Button(new Rect(12, foot, 146, 80), "Previous", Plate, previewFrom > 0))
            {
                previewFrom -= rows;
                Changed();
            }
            if (Button(new Rect(166, foot, 126, 80), "Next", Plate, previewFrom + rows < lines.Length))
            {
                previewFrom += rows;
                Changed();
            }
            Label(new Rect(304, foot, 256, 80), plan.Computing ? "Planning…" : "Estimate only", SoftText);
            if (RestoreSuspended(selected, foot))
                return;
            var can = selected.Any(v => v.CanAssign);
            if (Button(new Rect(W - 500, foot, 240, 80), "Add to the queue", Plate, can && Host.SessionFor(loco, false)?.Sort == null))
                Hand(world, selected, true);
            if (Button(new Rect(W - 252, foot, 240, 80), "Do it now", Primary, can && plan.Accepted > 0 && !plan.Computing))
                Hand(world, selected, false);
        }

        private static bool RestoreSuspended(List<JobView> selected, float foot)
        {
            var suspended = selected.Find(v => v.SuspendedAt != null);
            if (suspended == null)
                return false;
            var yard = suspended.SuspendedAt;
            var busy = PersistentJobs.Busy;
            if (Button(new Rect(W - 500, foot, 488, 80), busy ? "Restoring cars…" : $"Restore cars at {yard}", Primary, !busy))
            {
                TabletUi.Said(PersistentJobs.Suspended(yard) && PersistentJobs.Resume(yard)
                    ? $"Restoring cars at {yard}. Check the jobs before dispatch."
                    : $"Couldn't restore cars at {yard}. Check Persistent Jobs.");
                Changed();
            }
            return true;
        }

        private static void Movement(World world, JobView view, Rect r)
        {
            float x = r.x + 16, w = r.width - 32;
            Label(new Rect(x, r.y + 10, w, 48), view.Id + "   " + view.Kind, Section);
            var crew = Main.JobCrew(view.Id);
            if (view.Legs.Count == 0)
            {
                Label(new Rect(x, r.y + 70, w, 300), (crew == null ? "" : crew + "\n") + view.Blocked, Empty);
                return;
            }
            movement = Math.Min(movement, view.Legs.Count - 1);
            var leg = view.Legs[movement];
            if (Button(new Rect(x, r.y + 68, w, 62), $"Move {movement + 1}/{view.Legs.Count}   →   {leg.ToName}   ›", Plate, view.Legs.Count > 1))
            {
                movement = (movement + 1) % view.Legs.Count;
                carPage = 0;
                Changed();
            }
            var own = ConductorDesk.PlayerLoco?.trainset;
            const int rows = 5;
            int pages = Math.Max(1, (leg.Cars.Count + rows - 1) / rows);
            carPage = Math.Min(carPage, pages - 1);
            for (int i = 0; i < rows && carPage * rows + i < leg.Cars.Count; i++)
            {
                var car = leg.Cars[carPage * rows + i];
                var where = car == null ? "Unavailable" : own != null && car.trainset == own ? "In your train" : Dispatch.Where(car);
                Label(new Rect(x, r.y + 142 + i * 39, w, 38), (car == null ? "?" : car.ID) + "     " + where, Text);
            }
            if (pages > 1 && Button(new Rect(x, r.y + 342, w, 54), $"Cars   {carPage + 1}/{pages}   ›", Plate))
            {
                carPage = (carPage + 1) % pages;
                Changed();
            }
            var pickup = leg.Cars.Find(c => c != null && c.trainset != own);
            var hint = crew ?? (leg.There && (view.Settling || view.Blocked == null)
                ? (leg.Last ? "Keep the cars together, secure them and uncouple." : "Check the next booklet step.")
                : view.Blocked ?? (own == null ? "Board the locomotive you want to drive."
                : pickup != null ? $"Couple to the cut with {pickup.ID}, then check Jobs again."
                : $"Spot these cars on {leg.ToName}. Check the booklet before uncoupling."));
            Label(new Rect(x, r.y + 400, w, 108), hint, Empty);
            var can = crew == null && !leg.There && view.Blocked == null && ConductorDesk.CanPlan;
            if (Button(new Rect(x, r.yMax - 80, w, 68), pickup != null ? "Plan pickup" : "Plan delivery", Primary, can))
            {
                var why = ConductorDesk.PlanJob(world, view.Id, movement);
                if (why == null)
                    TabletUi.Go(TabletTab.Conductor);
                TabletUi.Said(why);
            }
        }

        private static void Hand(World world, List<JobView> chosen, bool queue)
        {
            var jobs = chosen.Where(v => v.CanAssign).Select(v => v.Job).ToList();
            if (!TabletMap.WorkJobs(world, jobs, queue))
                return;
            ticked.Clear();
            TabletUi.Go(TabletTab.Engineers);
        }

        private static void Bill(JobView v, Rect r)
        {
            var on = ticked.Contains(v.Id);
            Fill(r, Paper);
            Fill(new Rect(r.x, r.y, 10, r.height), KindColor(v.Kind));
            if (on)
            {
                Fill(new Rect(r.x - 3, r.y - 3, r.width + 6, 3), Brass2);
                Fill(new Rect(r.x - 3, r.yMax, r.width + 6, 3), Brass2);
                Fill(new Rect(r.x - 3, r.y, 3, r.height), Brass2);
                Fill(new Rect(r.xMax, r.y, 3, r.height), Brass2);
            }
            Fill(new Rect(r.x + 22, r.y + 20, 32, 32), CheckBorder);
            Fill(new Rect(r.x + 23, r.y + 21, 30, 30), CheckFill);
            if (on)
                Label(new Rect(r.x + 22, r.y + 20, 32, 32), Tint("✓", CheckMark), Centered(Text));
            Label(new Rect(r.x + 66, r.y + 4, r.width - 72, 34), $"<b>{v.Id}</b>  <size=23>{v.Kind}</size>", BillText);
            Label(new Rect(r.x + 66, r.y + 36, r.width - 72, 32), v.Warehouse != null ? "Warehouse · " + v.Warehouse : !v.CanAssign ? Tint("Not now: " + v.Blocked, BillBlocked) : v.Summary, BillSmall);
            if (Button(r, "", Invisible))
            {
                movement = carPage = 0;
                if (!ticked.Remove(v.Id))
                    ticked.Add(v.Id);
                Changed();
            }
        }

        // ---- Sort Yard ----

        /// <summary>Preview and confirmation sheet for sorting a yard bowl (interchange or station sub-yard).</summary>
        public static void Sort(World world, SortableBowl bowl)
        {
            var chosen = TabletUi.Chosen;
            var preview = SortRun.GetPreview(world, bowl, sortMode, chosen);
            var plan = preview.Assignment;
            var suspended = preview.SuspendedYard;

            var r = new Rect(12, Top, W - 24, PageH);
            Box(r, TabletSkin.Card);
            var x = r.x + 18;
            var width = r.width - 36;

            Label(new Rect(x, r.y + 12, width - 370, 56), $"<b>Sort {bowl.Name}</b>{(chosen != null ? Tint($"  for {chosen.ID}", Soft) : "")}", Big);
            if (Button(new Rect(r.xMax - 18 - 140 - 8 - 220, r.y + 12, 220, 56), "By destination", sortMode == SortMode.ByDestination ? PlateOn : Plate))
            {
                sortMode = SortMode.ByDestination;
                ResetSortPreview();
                Changed();
            }
            if (Button(new Rect(r.xMax - 18 - 140, r.y + 12, 140, 56), "By job", sortMode == SortMode.ByJob ? PlateOn : Plate))
            {
                sortMode = SortMode.ByJob;
                ResetSortPreview();
                Changed();
            }

            var well = new Rect(x, r.y + 78, width, PageH - 78 - 96);
            Box(well, Well);

            var bannerH = 0f;
            if (suspended != null)
            {
                bannerH = 64f;
                Label(new Rect(well.x + 14, well.y + 8, well.width - 28, 52),
                    Tint($"Persistent Jobs holds {suspended}'s cars suspended. Press Sort now to wake them and sort {bowl.Name}.", Brass2), Text);
            }
            else if (plan == null)
            {
                bannerH = 56f;
                Label(new Rect(well.x + 14, well.y + 8, well.width - 28, 44), Tint($"Planning preview for {bowl.Name}…", Soft), Text);
            }
            else if (!plan.Valid)
            {
                bannerH = 64f;
                Label(new Rect(well.x + 14, well.y + 8, well.width - 28, 52), Tint(string.Join("; ", plan.Problems), Alarm), Text);
            }
            else if (plan.AlreadySorted)
            {
                bannerH = 56f;
                Label(new Rect(well.x + 14, well.y + 8, well.width - 28, 44), Tint(plan.TotalCars == 0 ? $"No freight cars to sort in {bowl.Name}." : $"{bowl.Name} is already sorted.", Ok), Text);
            }

            if (plan != null)
            {
                var lines = plan.Lines;
                var listTop = well.y + 8 + bannerH;
                var listH = well.height - 16 - bannerH;
                const float rowH = 68f;
                var per = Mathf.Max(1, (int)(listH / rowH));
                var paged = lines.Count > per;
                sortFrom = Mathf.Clamp(sortFrom, 0, Math.Max(0, lines.Count - per));
                var rowW = well.width - 20 - (paged ? 72 : 0);

                for (var i = 0; i < per && sortFrom + i < lines.Count; i++)
                {
                    var line = lines[sortFrom + i];
                    var ry = listTop + i * rowH;
                    Label(new Rect(well.x + 14, ry, 230, rowH - 6), $"<b>{line.TrackName}</b>  {Tint($"{line.TrackLength:F0} m", Soft)}", Text);
                    string desc;
                    if (line.Blocked)
                        desc = Tint($"Skipped ({line.BlockedReason})", Alarm);
                    else if (line.Keys.Count == 0)
                        desc = Tint("Free (staging)", Soft);
                    else
                    {
                        var keys = string.Join(" + ", line.Keys.Select(SortAssignment.FormatKey));
                        var inPlace = line.AlreadyInPlace > 0 ? Tint($" ({line.AlreadyInPlace} in place)", Soft) : "";
                        desc = $"→ <b>{keys}</b> · {line.PlannedCars} car{(line.PlannedCars == 1 ? "" : "s")}{inPlace}";
                    }
                    Label(new Rect(well.x + 250, ry, rowW - 246, rowH - 6), desc, Text);
                }
                if (paged)
                {
                    if (Button(new Rect(well.xMax - 68, listTop, 60, 60), "▲", Plate, sortFrom > 0))
                    {
                        sortFrom -= per;
                        Changed();
                    }
                    if (Button(new Rect(well.xMax - 68, listTop + 68, 60, 60), "▼", Plate, sortFrom + per < lines.Count))
                    {
                        sortFrom += per;
                        Changed();
                    }
                }
            }

            var foot = r.yMax - 88;
            if (Button(new Rect(x, foot, 150, 76), "Back", Plate))
                TabletUi.CloseSort();

            var summaryText = chosen == null ? "Choose a loco first"
                : suspended != null ? $"{suspended} suspended · wakes on start"
                : plan == null ? "Planning preview…"
                : !plan.Valid ? "Can't sort"
                : plan.AlreadySorted ? "Already sorted"
                : $"{plan.TotalCars} car{(plan.TotalCars == 1 ? "" : "s")} · {SortRun.ModeLabel(sortMode)}";
            Label(new Rect(x + 164, foot, width - 164 - 472, 76), summaryText, SoftText);

            var activeSession = chosen != null ? Host.SessionFor(chosen, false) : null;
            var hasActiveRun = activeSession != null && (activeSession.Jobs != null || activeSession.Sort != null);
            var canSortNow = chosen != null && (suspended != null || (plan != null && plan.Valid && !plan.AlreadySorted && plan.TotalCars > 0));
            var canQueue = canSortNow && !hasActiveRun;
            if (Button(new Rect(r.xMax - 18 - 220 - 10 - 236, foot, 236, 76), "Add to the queue", Plate, canQueue))
                StartSort(world, bowl, queue: true);
            if (Button(new Rect(r.xMax - 18 - 220, foot, 220, 76), "Sort now", Primary, canSortNow))
                StartSort(world, bowl, queue: false);
        }

        private static void StartSort(World world, SortableBowl bowl, bool queue)
        {
            var mode = sortMode;
            var accepted = false;
            TabletUi.Order($"sorting {bowl.Name} ({SortRun.ModeLabel(mode)})", queue, s =>
            {
                var started = SortRun.Start(s, world, bowl, mode, queue, out var problems);
                accepted = started != null;
                if (accepted)
                    s.EndDepot();
                if (problems.Count > 0)
                    Main.Notify($"AI engineer: {s.Name}: {string.Join("; ", problems)}.");
                if (started == null)
                    TabletUi.Said($"Can't sort {bowl.Name} with {s.Name}.");
            });
            if (accepted)
                TabletUi.Go(TabletTab.Engineers);
        }
    }
}
