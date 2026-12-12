using AIEngineer.Core.Driving;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

/// <summary>Cars Persistent Jobs holds suspended in the yard a train runs to (#303).</summary>
public class SuspendedCarsTests
{
    /// <summary>12 km of main line (track 0) to a switch, and two yard tracks of 600 m (1 and 2).</summary>
    private static FakeWorld Line()
    {
        var b = new TrackGraphBuilder();
        var main = b.AddTrack(12000, new MapPoint(0, 0), new MapPoint(12000, 0));
        var one = b.AddTrack(600, new MapPoint(12000, 0), new MapPoint(12600, 0));
        var two = b.AddTrack(600, new MapPoint(12000, 0), new MapPoint(12600, 60));
        b.AddJunction(main, TrackEnd.End, new[] { (one, TrackEnd.Start), (two, TrackEnd.Start) }, new MapPoint(12000, 0));
        return new FakeWorld(b.Build());
    }

    /// <summary>Runs the train to track 1 with the given tracks' cars suspended, as the session does; they come back some seconds after they're asked for.</summary>
    private static (double AskedAt, double HeldAt, double SlowestOnTheRoad, int Asks, NetworkTrain Train, Engineer Engineer) Run(
        HashSet<int> suspended, double comesBackAfter)
    {
        var world = Line();
        var train = new NetworkTrain(world, new TrackPosition(0, 200), TrackDirection.Forward, 80);
        var engineer = new Engineer();
        engineer.GoTo(new Waypoint(new TrackPosition(1, 500)) { Label = "yard" });
        var hold = new SuspendedCars();
        double askedAt = double.NaN, heldAt = double.NaN, slowest = double.PositiveInfinity, asked = double.NaN, clock = 0;
        var asks = 0;
        Drive.Run(engineer, train, world, maxSeconds: 3000, until: () => engineer.Queue.Count == 0, onOutput: _ =>
        {
            clock += 0.2;
            if (engineer.Route == null)
                return;
            var left = SuspendedCars.Remaining(engineer.Route, engineer.LegIndex, engineer.Progress);
            if (train.EndA.Track == 0 && train.EndA.Offset > 3000 && train.EndA.Offset < 11000)
                slowest = Math.Min(slowest, train.SpeedTowardA);
            var step = hold.Next(SuspendedCars.DistanceTo(engineer.Route, engineer.LegIndex, engineer.Progress, suspended.Contains), engineer.StoppingDistance);
            if (step != SuspendedCarsStep.RunOn && double.IsNaN(asked))
            {
                asked = clock;
                askedAt = left;
                asks++;
            }
            if (!double.IsNaN(asked) && clock - asked > comesBackAfter)
            {
                asked = double.NaN;
                suspended.Remove(1);
                world.Occupancy.Add(1, new OccupiedSpan(300, 400, owner: 9));
                hold.Reset();
                engineer.Holding = null;
                engineer.Replan();
                return;
            }
            if (hold.Holding && double.IsNaN(heldAt))
                heldAt = left;
            engineer.Holding = hold.Holding ? "Waiting for the cars" : null;
        });
        return (askedAt, heldAt, slowest, asks, train, engineer);
    }

    [Fact]
    public void ADistantYardsCarsAreAskedForOnlyNearItAndTheTrainRunsOn()
    {
        var run = Run(new HashSet<int> { 1, 2 }, comesBackAfter: 20);
        Assert.Equal(1, run.Asks);
        Assert.InRange(run.AskedAt, SuspendedCars.AskWithin, 5500);
        Assert.True(double.IsNaN(run.HeldAt), $"held {run.HeldAt:F0} m off");
        // Planning again on the run costs it no speed.
        Assert.True(run.SlowestOnTheRoad > 10, $"down to {run.SlowestOnTheRoad:F1} m/s on the road");
    }

    [Fact]
    public void CarsSlowToComeBackHoldItShortOfTheirTrack()
    {
        var run = Run(new HashSet<int> { 1 }, comesBackAfter: 900);
        Assert.False(double.IsNaN(run.HeldAt));
        Assert.Equal(1, run.Asks);
        Assert.True(run.HeldAt < 3000, $"held {run.HeldAt:F0} m off");
        // It never reached the cars, back at 300 m on track 1, and stands short of them.
        Assert.False(run.Train.EndA.Track == 1 && run.Train.EndA.Offset > 300);
    }

    [Fact]
    public void CarsOnTheYardsOtherTracksDontMatter()
    {
        var run = Run(new HashSet<int> { 2 }, comesBackAfter: 20);
        Assert.Equal(0, run.Asks);
        Assert.Empty(run.Engineer.Queue);
        Assert.Equal(1, run.Train.EndA.Track);
    }

    [Fact]
    public void AHoldLastsThoughStoppingShortensTheStoppingDistance()
    {
        var hold = new SuspendedCars();
        Assert.Equal(SuspendedCarsStep.RunOn, hold.Next(8000, 900));
        Assert.Equal(SuspendedCarsStep.AskAndRunOn, hold.Next(3800, 900));
        Assert.Equal(SuspendedCarsStep.AskAndHold, hold.Next(1000, 900));
        Assert.Equal(SuspendedCarsStep.AskAndHold, hold.Next(600, 0));
        // Back: none on the way, though others in the yard may still be away.
        Assert.Equal(SuspendedCarsStep.RunOn, hold.Next(double.PositiveInfinity, 0));
        hold.Reset();
        Assert.False(hold.Holding);
    }

    [Fact]
    public void TracksAlreadyRunDontCount()
    {
        var pieces = new[] { new RoutePiece(5, 0, 1000), new RoutePiece(6, 0, 500) };
        var back = new[] { new RoutePiece(6, 500, 0), new RoutePiece(7, 0, 300) };
        var route = new Route(new List<RouteLeg>
        {
            new(pieces, Array.Empty<SwitchSetting>(), ConsistEnd.A, endsInReversal: true),
            new(back, Array.Empty<SwitchSetting>(), ConsistEnd.B, endsInReversal: false, startOverlap: 100),
        });
        Assert.Equal(1500 - 200 + 700, SuspendedCars.Remaining(route, 0, 200), 6);
        Assert.Equal(800, SuspendedCars.DistanceTo(route, 0, 200, t => t == 6), 6);
        Assert.Equal(0, SuspendedCars.DistanceTo(route, 0, 200, t => t == 5), 6);
        Assert.Equal(1300 + 400, SuspendedCars.DistanceTo(route, 0, 200, t => t == 7), 6);
        Assert.Equal(double.PositiveInfinity, SuspendedCars.DistanceTo(route, 0, 1200, t => t == 5));
        Assert.Equal(double.PositiveInfinity, SuspendedCars.DistanceTo(route, 1, 100, t => t == 5));
    }
}
