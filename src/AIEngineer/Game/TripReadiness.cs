using System;
using System.Collections.Generic;
using System.Linq;
using AIEngineer.Core.Driving;
using DV.CashRegister;
using DV.ThingTypes;
using UnityEngine;

namespace AIEngineer.Game
{
    /// <summary>On-demand observations. Reading these never creates an engineer or operates a control.</summary>
    internal static class TripReadiness
    {
        internal static string[] Get(TrainCar loco)
        {
            var rows = new List<string>();
            try
            {
                var set = loco != null ? loco.trainset : null;
                if (set == null)
                    return new[] { "Train unavailable." };
                var settings = Host.SessionFor(loco, false)?.Engineer.Settings ?? new EngineerSettings();
                var pipe = double.PositiveInfinity;
                var aux = double.PositiveInfinity;
                var cylinder = 0.0;
                int parked = 0, cut = 0, gaps = 0, missing = 0, derailed = 0;
                foreach (var car in set.cars)
                {
                    if (car == null)
                    {
                        missing++;
                        continue;
                    }
                    if (car.derailed)
                        derailed++;
                    var brakes = car.brakeSystem;
                    if (brakes == null)
                        missing++;
                    else
                    {
                        if (brakes.hasHandbrake && brakes.handbrakePosition > 0.01f)
                            parked++;
                        if (BrakesMod.IsCutOut(car))
                            cut++;
                        else if (!Session.IsPower(car))
                        {
                            cylinder = Math.Max(cylinder, BrakesMod.CylinderPressure(car));
                            var a = BrakesMod.AuxiliaryPressure(car);
                            if (!float.IsNaN(a))
                                aux = Math.Min(aux, a);
                        }
                        pipe = Math.Min(pipe, brakes.brakePipePressure - 1.0);
                    }
                    if (car != set.lastCar)
                    {
                        var next = set.cars[car.indexInTrainset + 1];
                        var frontMate = car.frontCoupler.coupledTo;
                        var joint = frontMate != null && frontMate.train == next ? car.frontCoupler : car.rearCoupler;
                        var mate = joint.coupledTo;
                        if (mate == null || mate.train != next || mate.coupledTo != joint ||
                            Session.PickupAirAction(joint.hoseAndCock, mate.hoseAndCock) != Session.AirJoint.Leave)
                            gaps++;
                    }
                }
                if (derailed > 0 || missing > 0)
                    rows.Add($"Check train: {derailed} derailed, {missing} missing brake readings.");
                rows.Add($"Handbrakes on: {parked}    Air gaps: {gaps}    Cut out: {cut}");
                if (!double.IsInfinity(pipe))
                {
                    rows.Add($"Min pipe {pipe:F1} bar (target {settings.ChargedPipe:F1})    Max car cylinder {cylinder:F1} bar");
                    if (pipe < settings.ChargedPipe || cylinder >= settings.ReleasedCylinder)
                        rows.Add("Check brake charge and release before departure.");
                }
                if (!double.IsInfinity(aux))
                    rows.Add($"Min auxiliary {aux:F1} bar (downhill target {settings.ChargedAuxDownhill:F1})");
                var bs = loco.brakeSystem;
                if (bs != null && bs.hasCompressor)
                    rows.Add($"Main reservoir {bs.mainReservoirPressure - 1:F1} bar");
                var sim = loco.SimController;
                var controls = sim?.controlsOverrider;
                var on = controls?.EngineOnReader;
                var valve = controls?.BrakeCutout;
                var fuses = sim?.SimulationFlow?.AllFuses;
                rows.Add("Engine " + (on == null ? "unknown" : on.IsOn ? "on" : "off")
                    + "    Brake valve " + (valve == null ? "unknown" : valve.Value > 0.5f ? "in" : "out")
                    + (fuses == null ? "" : $"    Fuses off: {fuses.Count(f => !f.State)}"));
                foreach (var car in set.cars)
                {
                    if (Session.IsPower(car))
                        Supplies(rows, car);
                }
            }
            catch (Exception)
            {
                rows.Add("Readings incomplete. Check the train before departure.");
            }
            return rows.ToArray();
        }

        private static void Supplies(List<string> rows, TrainCar car)
        {
            var component = car.GetComponent<CarPitStopParametersBase>();
            var values = component != null ? component.GetCarPitStopParameters() : null;
            if (values == null || values.Count == 0)
            {
                rows.Add($"{car.ID}: service readings unavailable.");
                return;
            }
            foreach (var pair in values)
            {
                var p = pair.Value;
                var name = Label(pair.Key);
                if (p == null || !(p.maxValue > 0 && p.maxValue < float.PositiveInfinity && p.value >= 0 && p.value <= p.maxValue))
                    rows.Add($"{car.ID}  {name} unknown");
                else
                {
                    var level = p.value / p.maxValue;
                    var repair = Array.IndexOf(ResourceTypes.DamageableResources, pair.Key) >= 0;
                    var warning = repair ? level < 1 ? "  (repair available)" : ""
                        : level < 0.2f ? "  (low, below 20%)" : "";
                    rows.Add($"{car.ID}  {name} {level * 100:F1}%{warning}");
                }
            }
        }

        internal static string Label(ResourceType type)
        {
            switch (type)
            {
                case ResourceType.Car_DMG: return "Body health";
                case ResourceType.Wheels_DMG: return "Wheel health";
                case ResourceType.ElectricalPowertrain_DMG: return "Electrical health";
                case ResourceType.MechanicalPowertrain_DMG: return "Mechanical health";
                case ResourceType.ElectricCharge: return "Charge";
                default: return type.ToString();
            }
        }
    }

    /// <summary>One already prepared service item. Never fills a basket, deposits
    /// money, debits the wallet, touches the register's change or retries Buy.</summary>
    internal sealed class ServiceItem
    {
        private CashRegisterWithModules register;
        private LocoResourceModule module;
        private TrainCar loco;
        private PitStopStation station;
        private ResourceType resource;
        private float units;
        private float price;
        internal double Cost { get; private set; }
        internal double Cash { get; private set; }
        internal string Description => $"{TripReadiness.Label(resource)}  +{units:G6}    ${Cost:N2}    Deposited ${Cash:N2}";

        internal static ServiceItem Read(TrainCar loco, out string why)
        {
            why = "Stop at a service station and prepare one item for this loco.";
            try
            {
                if (loco == null || loco.preventService || loco.derailed || loco.rb == null
                    || !(Math.Abs(loco.GetForwardSpeed()) < 0.05f) || CashRegisterBase.allCashRegisters == null)
                    return null;
                if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetType("MPAPI.MultiplayerAPI", false) != null))
                {
                    why = "With Multiplayer installed, use the station register.";
                    return null;
                }
                var stations = Resources.FindObjectsOfTypeAll<PitStopStation>().Where(s => s != null && s.isActiveAndEnabled
                    && s.gameObject.scene.IsValid() && s.pitstop != null && s.pitstop.isActiveAndEnabled
                    && s.pitstop.IsCarInPitStop() && s.pitstop.SelectedCar == loco).ToArray();
                if (stations.Length != 1)
                    return null;
                var station = stations[0];
                var pit = station.pitstop;
                if (pit.EligibleCarsCount != 1 || pit.SelectedIndex != 0 || pit.GetCarParameters(0) != loco.GetComponent<CarPitStopParametersBase>())
                {
                    why = "Shared or uncertain service bay. Use the station register.";
                    return null;
                }
                var modules = station.locoResourceModules.resourceModules;
                var registers = CashRegisterBase.allCashRegisters.OfType<CashRegisterWithModules>()
                    .Where(r => r != null && r.isActiveAndEnabled && r.registerModules != null
                        && r.registerModules.Any(m => m is LocoResourceModule lm && modules.Contains(lm))).ToArray();
                if (registers.Length != 1)
                    return null;
                var register = registers[0];
                why = "Use the register for shared, changing or unsupported baskets.";
                if (register.GetType() != typeof(CashRegisterWithModules) || register.IsProcessingTransaction
                    || register.registerModules.Length != modules.Length || modules.Length == 0
                    || modules.Distinct().Count() != modules.Length || modules.Any(m => m == null || m.GetType() != typeof(LocoResourceModule) || !register.registerModules.Contains(m)))
                    return null;
                ServiceItem item = null;
                foreach (var module in modules)
                {
                    var items = module.GetAllNonZeroPurchaseData();
                    if (items.Count == 0 && module.GetTotalUnitsInBasket() == 0 && module.GetTotalPrice() == 0)
                        continue;
                    if (item != null || items.Count != 1 || !module.isActiveAndEnabled || !module.IsReady || module.IsFlowing)
                        return null;
                    var data = items[0];
                    if (data.car != loco || !ReferenceEquals(data, module.Data)
                        || !(data.unitsToBuy > 0 && data.unitsToBuy <= module.BuyMaxLimit && data.pricePerUnit > 0)
                        || data.unitsToBuy != module.GetTotalUnitsInBasket() || data.TotalPrice != module.GetTotalPrice()
                        || !(data.TotalPrice > 0 && data.TotalPrice <= ServiceAuthorization.MaxLimit))
                        return null;
                    item = new ServiceItem
                    {
                        register = register, module = module, loco = loco, station = station, resource = module.resourceType,
                        units = data.unitsToBuy, price = data.pricePerUnit, Cost = data.TotalPrice, Cash = register.DepositedCash,
                    };
                }
                if (item == null)
                    why = "Prepare one item at the station, then stop the flow.";
                if (item == null || item.Cost != register.GetTotalCost() || !(item.Cash >= 0 && item.Cash <= item.Cost))
                    return null;
                why = null;
                return item;
            }
            catch (Exception)
            {
                why = "Service data unavailable. Use the station register.";
                return null;
            }
        }

        internal bool Same(ServiceItem other) => other != null && other.loco == loco && other.station == station
            && other.register == register && other.module == module && other.resource == resource
            && other.units == units && other.price == price && other.Cost == Cost;

        internal string Check(ServiceAuthorization approval, bool confirm)
        {
            var live = Read(loco, out var why);
            var decision = approval.Check(Time.realtimeSinceStartup, Same(live), live?.Cost ?? 0, live?.Cash ?? 0, confirm);
            if (decision == ServiceDecision.Waiting)
                return null;
            if (decision != ServiceDecision.BuyOnce)
                return why ?? "Approval expired or the item changed. Check the register.";
            try
            {
                return register.Buy() ? $"Purchased {TripReadiness.Label(resource)} for ${Cost:N2}." : "Register refused the purchase.";
            }
            catch (Exception)
            {
                return "Checkout interrupted. Check your receipt before trying again.";
            }
        }
    }
}
