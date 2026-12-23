using AIEngineer.Core.Driving;
using AIEngineer.Game;
using UnityEngine;
using static AIEngineer.UI.Tablet.TabletSkin;

namespace AIEngineer.UI.Tablet
{
    /// <summary>Wait orders append only. The map selection identifies a condition,
    /// never a place to drive to or a reason to discard the train's current work.</summary>
    internal static class WaitSheet
    {
        private static TrainCar requester, target;
        private static string requesterId, targetId;
        private static int track;
        private static string trackName;
        internal static bool Showing => requester != null && requester == TabletUi.Chosen;

        internal static void Open(int selectedTrack, string name, TrainCar other)
        {
            requester = TabletUi.Chosen;
            requesterId = Identity(requester);
            targetId = Identity(other);
            target = other;
            track = selectedTrack;
            trackName = name;
        }

        // Stock pools TrainCar components. A reused object must never satisfy a
        // condition that was issued against the previous car in that slot.
        private static string Identity(TrainCar car) =>
            car != null && car.logicCar != null ? car.CarGUID : null;

        internal static void Close()
        {
            requester = target = null;
            requesterId = targetId = null;
            track = -1;
            trackName = null;
        }

        internal static void Draw()
        {
            if (string.IsNullOrEmpty(requesterId) || Identity(requester) != requesterId
                || (!ReferenceEquals(target, null) && (string.IsNullOrEmpty(targetId) || Identity(target) != targetId)))
            {
                TabletUi.Said("Selection changed. Choose the cars again.");
                TabletUi.Go(TabletTab.Map);
                return;
            }
            Box(new Rect(12, 90, W - 24, 750), Panel);
            Label(new Rect(32, 108, 750, 62), $"Queue a wait for {requester.ID}", Big);
            if (Button(new Rect(W - 226, 104, 194, 68), "Cancel", Plate))
                TabletUi.Go(TabletTab.Map);
            Label(new Rect(32, 180, W - 64, 82),
                "Wait after current orders, or brake here if idle. Leave room for other crews to pass or both trains may be stuck.", Text);
            if (Button(new Rect(32, 282, 328, 80), "30 seconds", Plate))
                Add(OrderWait.Duration(30));
            if (Button(new Rect(376, 282, 328, 80), "2 minutes", Plate))
                Add(OrderWait.Duration(120));
            if (Button(new Rect(720, 282, 328, 80), "5 minutes", Plate))
                Add(OrderWait.Duration(300));
            if (Button(new Rect(32, 380, 500, 80), "Until I release it", Plate))
                Add(OrderWait.Player());
            var session = Host.SessionFor(requester, false);
            if (Button(new Rect(548, 380, 500, 80), "Sand at least 50%", Plate,
                session != null && session.HasState && session.State.SandLevel.HasValue))
                Add(OrderWait.Sand());

            if (track >= 0 && Button(new Rect(32, 478, W - 64, 80), $"All other cars clear of {trackName}", Plate))
                Add(OrderWait.Clearance(track, trackName));
            var car = target;
            var loco = requester;
            var carId = targetId;
            var locoId = requesterId;
            // The car despawned, or its place in the game taken by another: it never comes back as this one.
            System.Func<bool> gone = () => Identity(car) != carId;
            if (car != null && car != loco)
            {
                if (car.IsLoco)
                {
                    var other = Host.SessionFor(car, false);
                    var eligible = other != null && other.Jobs == null && other.Sort == null
                        && other.Engineer.Mode == EngineerMode.Waypoints && other.Engineer.Queue.Count > 0;
                    if (Button(new Rect(32, 478, W - 64, 80), $"{car.ID} finishes its current queue", Plate, eligible))
                    {
                        var wait = OrderWait.AfterCrew(Host.SessionFor(loco, true)?.Engineer, other.Engineer, car.ID);
                        if (wait == null)
                            TabletUi.Said("Cannot add a circular wait or wait on an empty queue.");
                        else
                            Add(wait);
                        Changed();
                    }
                }
                else if (car.logicCar != null && car.logicCar.capacity > 0)
                {
                    if (Button(new Rect(32, 576, 500, 80), $"{car.ID} loaded", Plate))
                        Add(OrderWait.Car(WaitKind.Loaded, car.ID, () => Identity(car) == carId &&
                            car.logicCar.capacity > 0 && car.logicCar.LoadedCargoAmount >= car.logicCar.capacity - 0.001f, gone));
                    if (Button(new Rect(548, 576, 500, 80), $"{car.ID} empty", Plate))
                        Add(OrderWait.Car(WaitKind.Empty, car.ID, () => Identity(car) == carId &&
                            car.logicCar.LoadedCargoAmount <= 0.001f, gone));
                }
                if (Button(new Rect(32, 674, W - 64, 76), $"{car.ID} coupled to {loco.ID}", Plate))
                    Add(OrderWait.Car(WaitKind.Coupled, car.ID, () => Identity(car) == carId && Identity(loco) == locoId &&
                        loco.trainset != null && car.trainset == loco.trainset, gone));
            }
            Label(new Rect(32, 760, W - 64, 64), "On Engineers, release a wait or remove it with ✕.", SoftText);
        }

        private static void Add(OrderWait wait)
        {
            var accepted = false;
            TabletUi.Order($"wait {wait.Message}", true, s =>
            {
                if (s.Helper != null || (s.Engineer.Mode != EngineerMode.Off && s.Engineer.Mode != EngineerMode.Waypoints))
                {
                    TabletUi.Said("Finish the current move or helper assignment before queuing a wait.");
                    return;
                }
                s.GiveOrder(wait.Order(), true);
                accepted = true;
            });
            if (accepted)
                TabletUi.Go(TabletTab.Engineers);
            Changed();
        }
    }
}
