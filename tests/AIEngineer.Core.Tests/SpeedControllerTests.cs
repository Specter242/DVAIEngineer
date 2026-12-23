using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class SpeedControllerTests
{
    private sealed record Run(double StopPosition, double MaxOverspeed, double Time, int ModeSwitches);

    /// <summary>Drives the sim train along a straight leg with one slow zone, to a stop.</summary>
    private static Run Drive(SimTrain train, ControlCapabilities caps, double stopAt, double maxSpeed, SpeedZone? zone = null, BrakingModel? braking = null, double settle = 5)
    {
        var planner = new SpeedPlanner();
        if (zone.HasValue)
            planner.Add(zone.Value);
        var model = braking ?? new BrakingModel(0.25, 3);
        var controller = new SpeedController();
        const double physicsDt = 0.02;
        const double tick = 0.2;
        var output = new ControlOutput();
        var maxOver = 0.0;
        var switches = 0;
        var wasBraking = false;
        var stillFor = 0.0;
        var time = 0.0;
        for (var since = tick; time < 1800; time += physicsDt, since += physicsDt)
        {
            if (since >= tick)
            {
                since = 0;
                var target = planner.TargetSpeed(train.Position, maxSpeed, stopAt, model);
                output = controller.Update(new ControlInput
                {
                    Speed = train.Speed,
                    Target = target,
                    ToStop = stopAt - train.Position,
                    Dt = tick,
                }, caps);
                if (controller.Braking != wasBraking && train.Speed > 0.5)
                    switches++;
                wasBraking = controller.Braking;
                maxOver = Math.Max(maxOver, train.Speed - planner.LimitAt(train.Position, maxSpeed));
            }
            train.Step(output.Throttle, Math.Max(output.TrainBrake, output.DynamicBrake * 0.6), output.LocoBrake, physicsDt);
            stillFor = Math.Abs(train.Speed) < 0.01 && train.Position > 1 ? stillFor + physicsDt : 0;
            if (stillFor > settle)
                break;
        }
        return new Run(train.Position, maxOver, time, switches);
    }

    private static readonly ControlCapabilities Freight = new() { HasTrainBrake = true };

    [Fact]
    public void StockCarsHelpAsDynamicBrakingBuildsOnADescent()
    {
        ControlOutput RunAt(double grade, bool dynamicBrake = true) =>
            new SpeedController().Update(new ControlInput
            {
                Speed = 8, Target = 7, ToStop = 500, Dt = 0.2, Uphill = grade,
            }, new ControlCapabilities { HasTrainBrake = true, HasDynamicBrake = dynamicBrake });
        var level = RunAt(0);
        var hill = RunAt(-0.021);
        Assert.True(hill.DynamicBrake > 0);
        Assert.Equal(level.DynamicBrake, hill.DynamicBrake);
        Assert.Equal(level.TrainBrake, RunAt(0.02).TrainBrake);
        Assert.InRange(RunAt(-0.014).TrainBrake, level.TrainBrake + 0.01, hill.TrainBrake - 0.01);
        Assert.Equal(RunAt(-0.021, false).TrainBrake, hill.TrainBrake, 6);
    }

    [Fact]
    public void AFreightStopsAtTheMark()
    {
        var run = Drive(new SimTrain(), Freight, stopAt: 2000, maxSpeed: 20);
        Assert.InRange(run.StopPosition, 1997, 2000.5);
        Assert.True(run.MaxOverspeed < 1.0, $"overspeed {run.MaxOverspeed:F2}");
        Assert.True(run.Time < 240, $"took {run.Time:F0} s");
    }

    [Fact]
    public void AFreightSlowsForAZoneAndHoldsIt()
    {
        var run = Drive(new SimTrain(), Freight, stopAt: 3000, maxSpeed: 20, zone: new SpeedZone(1200, 1600, 8));
        Assert.InRange(run.StopPosition, 2997, 3000.5);
        Assert.True(run.MaxOverspeed < 1.5, $"overspeed {run.MaxOverspeed:F2}");
        Assert.True(run.ModeSwitches <= 8, $"{run.ModeSwitches} switches between power and brake");
    }

    [Fact]
    public void ALightEngineStopsOnItsOwnBrake()
    {
        var engine = new SimTrain { Mass = 120_000, TrainBrakeDecel = 0, LocoBrakeDecel = 0.9 };
        var run = Drive(engine, new ControlCapabilities { HasTrainBrake = false }, stopAt: 600, maxSpeed: 12);
        Assert.InRange(run.StopPosition, 597, 600.5);
        Assert.True(run.MaxOverspeed < 1.0, $"overspeed {run.MaxOverspeed:F2}");
    }

    [Fact]
    public void AShortMoveCreepsToTheMark()
    {
        var run = Drive(new SimTrain(), Freight, stopAt: 12, maxSpeed: 4);
        Assert.InRange(run.StopPosition, 9, 12.5);
    }

    [Fact]
    public void ADowngradeIsHeldBack()
    {
        var run = Drive(new SimTrain { Grade = -0.012 }, Freight, stopAt: 2500, maxSpeed: 15);
        Assert.InRange(run.StopPosition, 2496, 2500.5);
        Assert.True(run.MaxOverspeed < 1.5, $"overspeed {run.MaxOverspeed:F2}");
    }

    [Fact]
    public void AHeavyTrainOnAnUpgradeGetsGoing()
    {
        // A DE2-like loco under loaded hoppers on a 0.8 % rise: the proportional part alone
        // (a third of the throttle at a yard target) can't start it (in game, 2026-11-05).
        var train = new SimTrain { Mass = 900_000, MaxTractiveForce = 120_000, Power = 500_000, Grade = 0.008 };
        // Standing short, it must get going again: a stand of 30 s ends the run.
        var run = Drive(train, Freight, stopAt: 200, maxSpeed: 8.4 / 3.6, braking: new BrakingModel(0.12, 10), settle: 30);
        Assert.InRange(run.StopPosition, 195, 200.5);
        Assert.True(run.Time < 600, $"took {run.Time:F0} s");
    }

    [Fact]
    public void ATrainThatWontMoveRestsTheMotorsInsteadOfBurningThem()
    {
        // Far too heavy for the loco on this rise: full throttle never moves it.
        var train = new SimTrain { Mass = 2_000_000, MaxTractiveForce = 60_000, Power = 300_000, Grade = 0.01 };
        var controller = new SpeedController();
        var fullFor = 0.0;
        var longestFull = 0.0;
        var rested = false;
        for (var t = 0.0; t < 300; t += 0.2)
        {
            var output = controller.Update(new ControlInput { Speed = train.Speed, Target = 2.3, ToStop = 200 - train.Position, Dt = 0.2 }, Freight);
            for (var k = 0; k < 10; k++)
                train.Step(output.Throttle, output.TrainBrake, output.LocoBrake, 0.02);
            fullFor = output.Throttle >= 0.6 ? fullFor + 0.2 : 0;
            longestFull = Math.Max(longestFull, fullFor);
            rested |= controller.Resting;
        }
        Assert.True(rested, "never rested the motors");
        Assert.True(longestFull <= controller.Tuning.StallLimit + 1, $"held high throttle {longestFull:F0} s at a stand");
        Assert.True(controller.Stalls >= 2);
    }

    [Fact]
    public void ALightShunterStopsWithoutSeeSawing()
    {
        // A DE2-like light engine, as on the first runs in game (2026-10-19): strong loco
        // brake, brisk acceleration. A 24 m move at 12 km/h used to alternate a full loco
        // brake with throttle every tick on the way in.
        var shunter = new SimTrain { Mass = 38_000, MaxTractiveForce = 60_000, Power = 400_000, TrainBrakeDecel = 0, LocoBrakeDecel = 1.5 };
        var run = Drive(shunter, new ControlCapabilities { HasTrainBrake = false }, stopAt: 24.4, maxSpeed: 12 / 3.6,
            braking: new BrakingModel(0.45, 1.5));
        Assert.InRange(run.StopPosition, 22.4, 24.9);
        Assert.True(run.ModeSwitches <= 2, $"{run.ModeSwitches} switches between power and brake");
    }

    [Fact]
    public void ALightShunterHoldsItsCapWithoutOvershooting()
    {
        // In game a DE2 running light overshot a 30 km/h cap to 33.7 (2026-10-19).
        var shunter = new SimTrain { Mass = 38_000, MaxTractiveForce = 60_000, Power = 400_000, TrainBrakeDecel = 0, LocoBrakeDecel = 1.5 };
        var run = Drive(shunter, new ControlCapabilities { HasTrainBrake = false }, stopAt: 1500, maxSpeed: 30 / 3.6,
            braking: new BrakingModel(0.45, 1.5));
        Assert.True(run.MaxOverspeed < 1.5 / 3.6, $"overspeed {run.MaxOverspeed * 3.6:F1} km/h");
        Assert.InRange(run.StopPosition, 1497, 1500.5);
    }

    [Fact]
    public void IcyRailsCapBrakingAndSandProactively()
    {
        var controller = new SpeedController();
        var light = new ControlCapabilities { HasTrainBrake = false };
        var dry = controller.Update(new ControlInput { Speed = 14, Target = 10, ToStop = 400, Dt = 0.2, RailAdhesion = 1.0 }, light);
        Assert.Equal(1.0, dry.LocoBrake, 2);
        Assert.False(dry.Sand);

        controller.Reset();
        var winter = controller.Update(new ControlInput { Speed = 14, Target = 10, ToStop = 400, Dt = 0.2, RailAdhesion = 0.50 }, light);
        Assert.True(winter.LocoBrake < 0.85, $"winter brake {winter.LocoBrake:F2} should be gentler than full");
        Assert.True(winter.Sand, "winter braking should sand proactively");

        controller.Reset();
        var drift = controller.Update(new ControlInput { Speed = 12, Target = 10.5, ToStop = 400, Dt = 0.2, RailAdhesion = 0.25 }, light);
        Assert.True(drift.LocoBrake <= 0.40, $"snowdrift brake {drift.LocoBrake:F2} should stay gentle");
        Assert.True(drift.Sand);
    }

    [Fact]
    public void WheelSlideModulatesBrakeDownAndRecoversWithSand()
    {
        var controller = new SpeedController();
        var light = new ControlCapabilities { HasTrainBrake = false, HasDynamicBrake = true };

        // Start braking moderately on winter rail.
        var o1 = controller.Update(new ControlInput { Speed = 10, Target = 8, ToStop = 250, Dt = 0.2, RailAdhesion = 0.50 }, light);
        Assert.True(o1.LocoBrake > 0.35);

        // Wheels lock into slide -> brake drops immediately and sand runs.
        var o2 = controller.Update(new ControlInput { Speed = 9.8, Target = 7.9, ToStop = 248, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = true, WheelSlideLevel = 0.6, LocoWheelSliding = true }, light);
        Assert.True(o2.LocoBrake < o1.LocoBrake - 0.15, $"expected slide cut: {o1.LocoBrake:F2} -> {o2.LocoBrake:F2}");
        Assert.True(o2.DynamicBrake <= o2.LocoBrake + 0.01);
        Assert.True(o2.Sand);

        // Continued slide cuts further toward SlideFloor so wheels unlock.
        var o3 = controller.Update(new ControlInput { Speed = 9.6, Target = 7.8, ToStop = 246, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = true, WheelSlideLevel = 0.65, LocoWheelSliding = true }, light);
        Assert.True(o3.LocoBrake < o2.LocoBrake || o3.LocoBrake <= controller.Tuning.SlideFloor + 0.01);

        // Once wheels unlock, ceiling holds briefly then ramps back up smoothly.
        var oClear = controller.Update(new ControlInput { Speed = 9.4, Target = 7.7, ToStop = 244, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = false }, light);
        Assert.Equal(o3.LocoBrake, oClear.LocoBrake, 2);
        var oRecovered = oClear;
        for (var i = 0; i < 15; i++)
            oRecovered = controller.Update(new ControlInput { Speed = 9.0, Target = 7.0, ToStop = 220, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = false }, light);
        Assert.True(oRecovered.LocoBrake > oClear.LocoBrake + 0.10, $"expected smooth recovery: {oClear.LocoBrake:F2} -> {oRecovered.LocoBrake:F2}");
    }

    [Fact]
    public void SlowAirNeverStepsUpTrainBrakeWhileWheelsSlide()
    {
        var controller = new SpeedController();
        var slowCaps = new ControlCapabilities { HasTrainBrake = true, SlowAir = true, HasDynamicBrake = true };

        // Initial air set on icy rail (far enough from stop to be on normal braking curve, not final-stop).
        var o1 = controller.Update(new ControlInput { Speed = 14, Target = 12, ToStop = 1500, Dt = 0.2, RailAdhesion = 0.50 }, slowCaps);
        Assert.True(o1.TrainBrake > 0 && o1.TrainBrake < controller.Tuning.AirFirstSet, $"icy slow-air first set {o1.TrainBrake:F2} should be gentler than dry {controller.Tuning.AirFirstSet:F2}");
        var setBeforeSlide = o1.TrainBrake;

        // While sliding for > AirStepWait seconds, airSet must NOT step higher, while loco/dynamic brake ease and sand runs.
        ControlOutput last = o1;
        for (var i = 0; i < 60; i++)
            last = controller.Update(new ControlInput { Speed = 13.5, Target = 10.0, ToStop = 1350, Dt = 0.2, RailAdhesion = 0.50, WheelSliding = true, WheelSlideLevel = 0.7, LocoWheelSliding = true }, slowCaps);
        Assert.Equal(setBeforeSlide, last.TrainBrake, 3);
        Assert.True(last.LocoBrake <= controller.Tuning.SlideFloor + 0.01);
        Assert.True(last.DynamicBrake <= controller.Tuning.SlideFloor + 0.01);
        Assert.True(last.Sand);
    }

    [Fact]
    public void EngineerPlansEarlierBrakingAndStopsOnMarkOnIcyRailWithWheelSlidePhysics()
    {
        // Straight 1200 m track.
        var b = new AIEngineer.Core.Tracks.TrackGraphBuilder();
        b.AddTrack(1200, new AIEngineer.Core.Tracks.MapPoint(0, 0), new AIEngineer.Core.Tracks.MapPoint(1200, 0));
        var graph = b.Build();
        var world = new SingleTrackWorld(graph);

        double TargetAt(double adhesion)
        {
            var eng = new Engineer();
            eng.SetWaypoints();
            eng.Enqueue(new Waypoint(new AIEngineer.Core.Tracks.TrackPosition(0, 1000)));
            var state = new TrainState
            {
                EndA = new AIEngineer.Core.Tracks.TrackPosition(0, 750),
                OutwardA = AIEngineer.Core.Tracks.TrackDirection.Forward,
                EndB = new AIEngineer.Core.Tracks.TrackPosition(0, 738),
                OutwardB = AIEngineer.Core.Tracks.TrackDirection.Backward,
                Length = 12,
                SpeedTowardA = 13.0,
                CarCount = 1,
                PowerCars = 1,
                LocoFront = AIEngineer.Core.Routing.ConsistEnd.A,
                LocoEnd = AIEngineer.Core.Routing.ConsistEnd.A,
                Owner = 1,
                OnTrack = true,
                CanMove = true,
                LocoMassShare = 1.0,
                RailAdhesion = adhesion,
                Controls = new ControlCapabilities { HasTrainBrake = false },
            };
            eng.Tick(0.2, state, world);
            return eng.TargetSpeed;
        }

        var dryTarget = TargetAt(1.0);
        var winterTarget = TargetAt(0.50);
        var driftTarget = TargetAt(0.25);
        Assert.True(winterTarget < dryTarget - 2.0, $"winter target {winterTarget:F1} should be well below dry {dryTarget:F1}");
        Assert.True(driftTarget < winterTarget - 2.0, $"snowdrift target {driftTarget:F1} should be well below winter {winterTarget:F1}");

        // Closed-loop stop on icy rail (adhesion 0.35) where braking above 0.45 triggers DV-like wheel slide (grip drops to 20 %, braking force drops to 40 %).
        var eng2 = new Engineer();
        eng2.SetWaypoints();
        eng2.Enqueue(new Waypoint(new AIEngineer.Core.Tracks.TrackPosition(0, 1000)));
        double pos = 400, speed = 13.5, slide = 0;
        var slidingTicks = 0;
        for (var step = 0; step < 1500; step++)
        {
            var state = new TrainState
            {
                EndA = new AIEngineer.Core.Tracks.TrackPosition(0, pos),
                OutwardA = AIEngineer.Core.Tracks.TrackDirection.Forward,
                EndB = new AIEngineer.Core.Tracks.TrackPosition(0, pos - 12),
                OutwardB = AIEngineer.Core.Tracks.TrackDirection.Backward,
                Length = 12,
                SpeedTowardA = speed,
                CarCount = 1,
                PowerCars = 1,
                LocoFront = AIEngineer.Core.Routing.ConsistEnd.A,
                LocoEnd = AIEngineer.Core.Routing.ConsistEnd.A,
                Owner = 1,
                OnTrack = true,
                CanMove = true,
                LocoMassShare = 1.0,
                RailAdhesion = 0.35,
                WheelSliding = slide > 0.01,
                WheelSlideLevel = slide,
                LocoWheelSliding = slide > 0.01,
                Controls = new ControlCapabilities { HasTrainBrake = false },
            };
            var outp = eng2.Tick(0.2, state, world);
            for (var k = 0; k < 10; k++)
            {
                var sandMult = outp.Controls.Sand ? 1.4 : 1.0;
                var limit = 0.35 * sandMult * 1.1 * (1.0 - 0.8 * slide);
                var reqDecel = outp.Controls.LocoBrake * 1.2;
                if (speed > 0.05 && reqDecel > limit)
                    slide = Math.Min(1.0, slide + 0.08);
                else
                    slide = Math.Max(0.0, slide - 0.15);
                var actualDecel = slide > 0.01 ? reqDecel * (1.0 - 0.6 * slide) : reqDecel;
                var accel = outp.Controls.Throttle * 0.6 - actualDecel;
                speed = Math.Max(0, speed + accel * 0.02);
                pos += speed * 0.02;
            }
            if (slide > 0.05)
                slidingTicks++;
            if (eng2.Queue.Count == 0 && speed < 0.05)
                break;
        }
        Assert.InRange(pos, 995.0, 1003.0);
        Assert.True(slidingTicks < 10, $"too much wheel slide ({slidingTicks} ticks) on icy stop");
    }

    private sealed class SingleTrackWorld : IEngineerWorld
    {
        public SingleTrackWorld(AIEngineer.Core.Tracks.TrackGraph graph)
        {
            Graph = graph;
            Router = new AIEngineer.Core.Routing.Router(graph);
            Occupancy = new AIEngineer.Core.Routing.OccupancyIndex();
        }
        public AIEngineer.Core.Tracks.TrackGraph Graph { get; }
        public AIEngineer.Core.Routing.Router Router { get; }
        public AIEngineer.Core.Routing.OccupancyIndex Occupancy { get; }
        public MeetBoard? Meets => null;
        public int SelectedBranch(int junction) => 0;
        public bool CanThrow(int junction, int owner) => true;
        public bool Jammed(int junction, int owner) => false;
        public bool PointsOccupied(int junction) => false;
        public void Throw(int junction, int branch, int owner) { }
        public void Reserve(int junction, int owner) { }
    }
}
