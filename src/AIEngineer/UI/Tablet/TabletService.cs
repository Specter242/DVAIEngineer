using System;
using AIEngineer.Core.Driving;
using AIEngineer.Game;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    /// <summary>One visit to the service sheet. No authority or budget survives leaving it.</summary>
    internal static class TabletService
    {
        private static readonly int[] Limits = { 0, 100, 500, 1000, ServiceAuthorization.MaxLimit };
        private static TrainCar loco;
        private static string identity;
        private static int from, limit;
        private static string[] lines;
        private static float nextRead, lastDraw, nextCheck;
        private static ServicePolicy policy;
        private static ServiceItem quote;
        private static ServiceAuthorization armed;
        private static string note;

        internal static void Open(TrainCar car)
        {
            Close();
            TabletUi.Chosen = car;
            loco = car;
            identity = car?.logicCar == null ? null : car.CarGUID;
        }

        internal static void Close()
        {
            loco = null;
            identity = null;
            lines = null;
            from = 0;
            Reset(ServicePolicy.Manual);
        }

        private static void Reset(ServicePolicy next, string message = null)
        {
            armed = null;
            quote = null;
            note = message;
            limit = 0;
            policy = next;
        }

#if !PUBLIC_RELEASE
        internal static bool Visible => loco != null;
#endif

        internal static bool Draw(World world)
        {
            if (loco == null || loco.logicCar == null || string.IsNullOrEmpty(identity) || loco.CarGUID != identity
                || TabletUi.Chosen != loco || TabletFleet.Visible)
            {
                if (!ReferenceEquals(loco, null))
                    Close();
                return false;
            }
            var now = Time.realtimeSinceStartup;
            if (armed != null && (now - lastDraw > 2f || now < lastDraw))
                Reset(ServicePolicy.Manual, "Service sheet inactive. Approval canceled.");
            lastDraw = now;
            if (lines == null || now >= nextRead)
            {
                lines = TripReadiness.Get(loco);
                nextRead = now + 1;
            }
            Box(new Rect(12, 84, W - 24, 760), Card);
            Label(new Rect(32, 90, 790, 60), $"Trip checks and service for {loco.ID}", Big);
            if (Button(new Rect(876, 92, 170, 56), "Back", Plate))
            {
                Close();
                Changed();
            }
            Box(new Rect(30, 156, W - 60, 304), Well);
            const int rows = 8;
            from = Mathf.Clamp(from, 0, Math.Max(0, lines.Length - rows));
            for (var i = 0; i < rows && from + i < lines.Length; i++)
                Label(new Rect(44, 164 + i * 36, 876, 36), lines[from + i], Small);
            if (lines.Length > rows)
            {
                if (Button(new Rect(932, 168, 104, 84), "▲", Plate, from > 0))
                {
                    from -= rows;
                    Changed();
                }
                Label(new Rect(932, 262, 110, 68), $"{from + 1}–{from + rows}", Small);
                if (Button(new Rect(932, 364, 104, 84), "▼", Plate, from + rows < lines.Length))
                {
                    from += rows;
                    Changed();
                }
            }
            if (HeldBack.PitPayment)
            {
                Policy(32, ServicePolicy.Manual);
                Policy(260, ServicePolicy.Confirm);
                Policy(488, ServicePolicy.Automatic);
            }
            else
                Label(new Rect(32, 474, 680, 60), "Pay for repairs and supplies at the station.", Text);
            if (Button(new Rect(730, 474, 316, 60), "Route to service", Plate, armed == null))
            {
                var car = loco;
                Close();
                TabletUi.Service(car, world, false);
                Changed();
            }
            if (policy == ServicePolicy.Manual)
            {
                Label(new Rect(32, 556, 1016, 44), HeldBack.PitPayment ? "Routing replaces orders and stops at the pit. Pay at the station."
                    : "Routing replaces orders and stops at the pit.", Text);
                Label(new Rect(32, 610, 1016, 44), "Checks are advisory. Low supplies mean below 20% of capacity.", SoftText);
                if (HeldBack.PitPayment)
                    Label(new Rect(32, 666, 1016, 48), note ?? "Tablet spending is off.", Brass2Text);
                if (Button(new Rect(32, 734, 396, 76), "Service and return", Plate))
                {
                    var car = loco;
                    Close();
                    TabletUi.Service(car, world, false, roundTrip: true);
                    Changed();
                }
                Label(new Rect(448, 718, 592, 108), "Stopped single loco only. Press Release after service to return here.", Small);
                return true;
            }

            Label(new Rect(32, 540, 1016, 42), policy == ServicePolicy.Automatic
                ? "Arm once before depositing. Keep this sheet open for up to 30 seconds."
                : "Prepare one item and deposit its exact cost at the pit before confirming.", Small);
            Label(new Rect(32, 584, 178, 58), "One-time cap", Small);
            for (var i = 0; i < Limits.Length; i++)
            {
                if (Button(new Rect(218 + i * 168, 584, 156, 58), $"${Limits[i]}", i == limit ? PlateOn : Plate, armed == null))
                {
                    Reset(policy);
                    limit = i;
                    Changed();
                }
            }
            Label(new Rect(32, 648, 1016, 44), quote?.Description ?? note ?? "Prepare one item. The tablet never draws from your wallet.", Small);
            Label(new Rect(32, 696, 1016, 44), armed != null ? "Armed for one purchase. Deposit the exact amount or cancel."
                : quote != null && quote.Cost > Limits[limit] ? "Above cap. Choose a new limit and read the item again."
                : quote != null && policy == ServicePolicy.Confirm && quote.Cash != quote.Cost ? "Deposit the exact cost and read the item again."
                : quote != null && policy == ServicePolicy.Automatic && quote.Cash != 0 ? "Already deposited. Use Confirm or pay at the register."
                : "Only the item shown may be bought. Changing the cap clears it.", Brass2Text);
            if (Button(new Rect(32, 754, 312, 70), "Read item", Plate, armed == null && limit > 0))
            {
                quote = ServiceItem.Read(loco, out note);
                Changed();
            }
            if (Button(new Rect(358, 754, 288, 70), "Cancel", Plate))
            {
                Reset(ServicePolicy.Manual, "Approval canceled. Station basket unchanged.");
                Changed();
            }
            var confirm = policy == ServicePolicy.Confirm;
            var canBuy = quote != null && quote.Cost <= Limits[limit] && (confirm ? quote.Cash == quote.Cost : quote.Cash == 0);
            if (Button(new Rect(660, 754, 386, 70), confirm ? "Confirm purchase" : "Arm once", Primary, armed == null && canBuy))
            {
                armed = new ServiceAuthorization(policy, Limits[limit], quote.Cost, now);
                nextCheck = now;
            }
            // Process cancellation first, even on the frame the exact cash arrives.
            if (armed != null && now >= nextCheck)
            {
                nextCheck = now + 0.5f;
                var result = quote.Check(armed, confirm);
                if (result != null)
                {
                    Reset(ServicePolicy.Manual, result);
                    Changed();
                }
            }
            return true;
        }

        private static void Policy(float x, ServicePolicy mode)
        {
            if (Button(new Rect(x, 474, 216, 60), mode.ToString(), policy == mode ? PlateOn : Plate))
            {
                Reset(mode);
                Changed();
            }
        }
    }
}
