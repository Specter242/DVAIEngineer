using System.Collections.Generic;
using LocoSim.Implementations;
using UnityModManagerNet;

namespace AIEngineer.Game
{
    /// <summary>Services only the engine this crew drives, using the same refill requests as StartupHelper.</summary>
    internal sealed class SteamOiling
    {
        private const float CupMinimum = 0.55f;
        private const float LubricatorMinimum = 0.8f;
        private readonly List<ManualOilingPoints> cups = new List<ManualOilingPoints>();
        private readonly List<(Port Level, Port Request, PortReference Supply)> pumps =
            new List<(Port, Port, PortReference)>();
        private readonly UnityModManager.ModEntry autoOiler = UnityModManager.FindMod("DVAutoOiler");
        private float nextCheck;
        private bool warned;

        public SteamOiling(SimulationFlow flow)
        {
            foreach (var component in flow.OrderedSimComps)
            {
                if (component is ManualOilingPoints points)
                    cups.Add(points);
                if (!(component is MechanicalLubricator pump))
                    continue;

                // Each pump has its own level and supply, which can come from a coupled tender.
                var levelId = SimConsts.GetFullId(pump.id, "LUBRICATION_NORMALIZED");
                var requestId = SimConsts.GetFullId(pump.id, "SPECIAL_REQUEST");
                var supplyId = SimConsts.GetFullId(pump.id, "OIL");
                var level = pump.GetAllPorts().Find(p => p.id == levelId);
                var request = pump.GetAllPorts().Find(p => p.id == requestId);
                var supply = pump.GetAllPortReferences().Find(p => p.id == supplyId);
                if (level != null && request != null && supply != null)
                    pumps.Add((level, request, supply));
            }
        }

        public void Tick(float now, TrainCar loco)
        {
            // DV Auto-Oiler recognizes active AI Engineer sessions. Respect its settings, including disabled tasks.
            if (now < nextCheck || autoOiler?.Active == true)
                return;
            nextCheck = now + 1f;

            var shortOfOil = false;
            foreach (var pump in pumps)
            {
                if (!(pump.Level.Value < LubricatorMinimum))
                    continue;
                if (!(pump.Supply.Value > 0f))
                {
                    shortOfOil = true;
                    continue;
                }
                // The pump reacts to a change and leaves its request high, including after game startup.
                pump.Request.ExternalValueUpdate(MechanicalLubricator.SR_HANDLED);
                pump.Request.ExternalValueUpdate(MechanicalLubricator.SR_INSTANT_REFILL_CODE);
                pump.Request.ExternalValueUpdate(MechanicalLubricator.SR_HANDLED);
            }
            foreach (var group in cups)
            {
                // The aggregate gauge reads full when drivetrain failures are disabled.
                foreach (var cup in group.oilingPoints)
                {
                    if (!(cup.oilLevelNormalizedReadOut.Value < CupMinimum))
                        continue;
                    if (group.oilStorage.Value > 0f)
                        group.specialRequestExtIn.ExternalValueUpdate(ManualOilingPoints.SR_INSTANT_REFILL_CODE);
                    else
                        shortOfOil = true;
                    break; // One request fills the whole group and clears itself.
                }
            }
            if (shortOfOil && !warned)
                Main.Notify($"AI engineer: {loco.ID} has no oil supply. Check the reserve or the tender connection.");
            warned = shortOfOil;
        }
    }
}
