using System;
using System.Linq;
using AIEngineer.Game;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    internal static class TabletSaved
    {
        private const int Rows = 6;
        private static int from;
        internal static bool Visible { get; private set; }

        internal static void Close()
        {
            Visible = false;
            from = 0;
        }

        internal static float DrawToggle(Rect strip)
        {
            var count = AssignmentSaves.Pending.Count;
            if (TabletUi.Page != TabletTab.Engineers || TabletUi.Sorting != null || count == 0 && !Visible)
                return 0;
            if (Button(new Rect(strip.xMax - 506, strip.y, 180, strip.height),
                Visible ? "Crews" : $"Saved · {count}", Visible ? PlateOn : Plate))
            {
                TabletService.Close();
                TabletFleet.Close();
                TabletPages.CloseHistory();
                Visible = !Visible;
                from = 0;
                Changed();
            }
            return 188;
        }

        internal static void Draw()
        {
            var work = AssignmentSaves.Pending;
            Label(new Rect(24, 84, 716, 64), "Held or flagged work needs individual review.", Small);
            if (Button(new Rect(748, 84, 320, 64), "Resume valid", Plate, work.Any(d => d.BulkEligible)))
            {
                var started = 0;
                for (var i = work.Count - 1; i >= 0; i--)
                    if (work[i].BulkEligible && AssignmentSaves.Resume(work[i]))
                        started++;
                TabletUi.Said($"Resumed {started}. Still paused: {work.Count}");
                Changed();
            }
            from = Math.Min(from, Math.Max(0, work.Count - 1) / Rows * Rows);
            for (var row = 0; row < Rows && row + from < work.Count; row++)
            {
                var d = work[row + from];
                var y = 156 + row * 101;
                Box(new Rect(12, y, W - 24, 93), Card);
                Label(new Rect(26, y + 2, 700, 42), d.Name + (d.Held ? " · Held by request" : " · Paused"), Brass2Text);
                var issue = d.Problem ?? d.Blocked ?? d.Review;
                Label(new Rect(26, y + 44, 700, 42), issue == null ? d.Summary : Tint(issue, Alarm), Small);
                if (Button(new Rect(734, y + 12, 156, 68), "Resume", Plate, d.Blocked == null))
                {
                    TabletUi.Said(AssignmentSaves.Resume(d) ? $"{d.Name} resumed" : $"{d.Name}: {d.Problem}");
                    Changed();
                }
                if (Button(new Rect(898, y + 12, 158, 68), "Discard", Plate))
                {
                    AssignmentSaves.Discard(d);
                    TabletUi.Said($"Discarded saved work for {d.Name}");
                    Changed();
                }
            }
            if (work.Count == 0)
                Label(new Rect(32, 184, W - 64, 70), "No saved assignments left to review.", SoftText);
            if (Button(new Rect(12, 772, 162, 64), "Previous", Plate, from > 0))
            {
                from -= Rows;
                Changed();
            }
            if (work.Count > 0)
                Label(new Rect(186, 772, W - 372, 64), $"{from + 1}–{Math.Min(work.Count, from + Rows)} of {work.Count}", Centered(SoftText));
            if (Button(new Rect(W - 174, 772, 162, 64), "Next", Plate, from + Rows < work.Count))
            {
                from += Rows;
                Changed();
            }
        }
    }
}
