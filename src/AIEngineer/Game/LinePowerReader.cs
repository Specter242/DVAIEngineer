using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AIEngineer.Core.Driving;
using LocoSim.Implementations;

namespace AIEngineer.Game
{
    /// <summary>Read the installed electrical simulation without requiring either mod or operating its switches.</summary>
    internal sealed class LinePowerReader
    {
        // Rebind when the game replaces a car's simulation. Cache negative
        // matches too. SimulationFlow.TryGetPort logs errors for absent ports.
        private static readonly ConditionalWeakTable<SimulationFlow, LinePowerReader> Readers =
            new ConditionalWeakTable<SimulationFlow, LinePowerReader>();
        private static readonly ConditionalWeakTable<SimulationFlow, LinePowerReader>.CreateValueCallback Bind =
            flow => new LinePowerReader(flow);

        private readonly Port dcVoltage;
        private readonly Fuse breaker;
        private readonly List<Port> buses;

        private LinePowerReader(SimulationFlow flow)
        {
            foreach (var port in flow.AllPorts)
                if (port.id == "[CustomSimulation].RELATIVE_SUPPLY_VOLTAGE")
                    dcVoltage = port;
            if (dcVoltage != null)
                foreach (var fuse in flow.AllFuses)
                    if (fuse.id == "[MainBreakerContacts].CLOSED")
                        breaker = fuse;

            // CatenaryForCCL combines collectors and applies the maker's
            // voltage overrides here. Wire voltage alone can be live even
            // with both pantographs down.
            foreach (var component in flow.OrderedSimComps)
            {
                if (component.GetType().FullName != "catenary_for_CCL.importer.power_bus_bar")
                    continue;
                foreach (var port in component.GetAllPorts())
                    if (port.id.EndsWith(".SUPPLY_VOLTAGE", StringComparison.Ordinal))
                    {
                        if (buses == null)
                            buses = new List<Port>(1);
                        buses.Add(port);
                    }
            }
        }

        public static LinePower Read(TrainCar car)
        {
            var flow = car?.SimController?.simFlow;
            if (flow == null)
                return LinePower.Unknown;
            var reader = Readers.GetValue(flow, Bind);
            if (reader.dcVoltage != null && reader.breaker != null)
                return OverheadSupply.Read(reader.dcVoltage.Value, reader.breaker.State);
            if (reader.buses == null)
                return LinePower.Unknown;
            foreach (var bus in reader.buses)
                if (OverheadSupply.Read(bus.Value, true) == LinePower.Live)
                    return LinePower.Live;
            return LinePower.NoVoltage;
        }
    }
}
