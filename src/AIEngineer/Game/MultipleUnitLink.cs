using System.Collections.Generic;
using DV.MultipleUnit;

namespace AIEngineer.Game
{
    /// <summary>
    /// Inspects multiple-unit (MU) connections between locomotives — both
    /// physical MU cables and wireless MU channels — so a helper never fights
    /// an MU link to the lead, and an MU'd group of diesels can help as one
    /// behind a steam lead.
    /// </summary>
    internal static class MultipleUnitLink
    {
        // Reused scratch queue/set for O(N) zero-allocation graph walks over a consist.
        private static readonly List<MultipleUnitModule> Queue = new List<MultipleUnitModule>(16);
        private static readonly HashSet<MultipleUnitModule> Seen = new HashSet<MultipleUnitModule>();

        /// <summary>MU forwards one setting to every unit. Can we rely on the same cab spec throughout?</summary>
        public static bool SameCabThroughout(TrainCar root)
        {
            if (root.muModule == null)
                return true;
            Walk(root.muModule);
            for (var i = 1; i < Queue.Count; i++)
            {
                var partner = Queue[i]?.train;
                if (partner == null || partner.carLivery != root.carLivery)
                    return false;
            }
            return true;
        }

        /// <summary>True if <paramref name="a"/> and <paramref name="b"/> share any MU link (cable, wireless channel, or chain of both).</summary>
        public static bool AreLinked(TrainCar a, TrainCar b)
        {
            if (a == null || b == null || a == b)
                return false;
            var ma = a.muModule;
            var mb = b.muModule;
            if (ma == null || mb == null)
                return false;
            Walk(ma);
            return Seen.Contains(mb);
        }

        /// <summary>
        /// Fills <paramref name="group"/> with <paramref name="root"/> plus any
        /// other locomotives linked to it via MU cables or wireless MU channels.
        /// </summary>
        public static void CollectGroup(TrainCar root, List<TrainCar> group)
        {
            group.Clear();
            if (root == null)
                return;
            var mod = root.muModule;
            if (mod == null)
            {
                group.Add(root);
                return;
            }
            Walk(mod);
            for (var i = 0; i < Queue.Count; i++)
            {
                var car = Queue[i]?.train;
                if (car != null)
                    group.Add(car);
            }
            if (group.Count == 0)
                group.Add(root);
        }

        /// <summary>
        /// If <paramref name="car"/> is currently slaved to another locomotive
        /// on a wireless MU channel, returns that transmitter; else null.
        /// </summary>
        public static TrainCar WirelessTransmitterOf(TrainCar car)
        {
            var mod = car?.muModule;
            var tx = mod?.RemoteChannel?.Transmitter;
            if (tx == null || tx == mod)
                return null;
            return tx.train;
        }

        private static void Walk(MultipleUnitModule start)
        {
            Queue.Clear();
            Seen.Clear();
            if (start == null)
                return;
            Seen.Add(start);
            Queue.Add(start);
            for (var i = 0; i < Queue.Count; i++)
            {
                var cur = Queue[i];
                var front = cur.FrontCable?.connectedTo?.muModule;
                if (front != null && Seen.Add(front))
                    Queue.Add(front);
                var rear = cur.RearCable?.connectedTo?.muModule;
                if (rear != null && Seen.Add(rear))
                    Queue.Add(rear);
                var channel = cur.RemoteChannel;
                if (channel?.devices != null)
                {
                    foreach (var dev in channel.devices)
                        if (dev != null && Seen.Add(dev))
                            Queue.Add(dev);
                }
            }
        }
    }
}
