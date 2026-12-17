using AIEngineer.Core.Booklet;
using AIEngineer.Core.Routing;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class SidingRoutingTests
{
    private const int Yard = 0;

    /// <summary>
    /// West (track 0) to east (track 3), by a loop of two tracks between
    /// two switches: a yard's car track (500 m, branch 0 at each switch)
    /// and the main line round it (<paramref name="mainLength"/>, branch 1).
    /// </summary>
    private static (TrackGraph Graph, int West, int Siding, int Main, int East, int Entry) Loop(
        double mainLength, bool eastInYard = false, bool westInYard = false)
    {
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(1000, new MapPoint(-1000, 0), new MapPoint(0, 0));
        var siding = b.AddTrack(500, new MapPoint(0, 0), new MapPoint(500, 0));
        var main = b.AddTrack(mainLength, new MapPoint(0, 0), new MapPoint(500, 0));
        var east = b.AddTrack(1000, new MapPoint(500, 0), new MapPoint(1500, 0));
        var entry = b.AddJunction(west, TrackEnd.End, new[] { (siding, TrackEnd.Start), (main, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (siding, TrackEnd.End), (main, TrackEnd.End) }, new MapPoint(500, 0));
        b.SetYard(siding, Yard, siding: true);
        if (eastInYard)
            b.SetYard(east, Yard, siding: false);
        if (westInYard)
            b.SetYard(west, Yard, siding: false);
        return (b.Build(), west, siding, main, east, entry);
    }

    /// <summary>A 50 m train on the west track heading east, bound for the east track.</summary>
    private static RouteRequest EastBound(int west, int east) => new RouteRequest
    {
        EndA = new TrackPosition(west, 100),
        OutwardA = TrackDirection.Backward,
        EndB = new TrackPosition(west, 150),
        OutwardB = TrackDirection.Forward,
        TrainLength = 50,
        Goal = new TrackPosition(east, 500),
        AllowReversals = false,
    };

    private static int BranchTaken(Route route, int junction) =>
        route.Legs.SelectMany(l => l.Switches).Single(s => s.Junction == junction).Branch;

    [Fact]
    public void ThroughTrafficTakesTheMainLineRoundAYardsCarTrack()
    {
        var (g, west, _, _, east, entry) = Loop(mainLength: 800);
        var route = new Router(g).Find(EastBound(west, east));
        Assert.NotNull(route);
        Assert.Equal(1, BranchTaken(route, entry));
    }

    [Fact]
    public void WithoutThePenaltyTheCarTrackIsTheShorterWay()
    {
        var (g, west, _, _, east, entry) = Loop(mainLength: 800);
        var request = EastBound(west, east);
        request.SidingPenalty = 0;
        var route = new Router(g).Find(request);
        Assert.NotNull(route);
        Assert.Equal(0, BranchTaken(route, entry));
    }

    [Fact]
    public void AWayRoundLongerThanThePenaltyLosesToTheCarTrack()
    {
        var (g, west, _, _, east, entry) = Loop(mainLength: 500 + Router.SidingPenalty + 100);
        var route = new Router(g).Find(EastBound(west, east));
        Assert.NotNull(route);
        Assert.Equal(0, BranchTaken(route, entry));
    }

    [Fact]
    public void MissingACarTrackIsNotWorthAReversal()
    {
        Assert.True(Router.SidingPenalty < new RouteRequest().ReversalPenalty);
        // East is reached by the car track straight on, or by a spur to the south, reversing, and the main line from there.
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(1000, new MapPoint(-1000, 0), new MapPoint(0, 0));
        var siding = b.AddTrack(500, new MapPoint(0, 0), new MapPoint(500, 0));
        var spur = b.AddTrack(300, new MapPoint(0, 0), new MapPoint(300, -50));
        var main = b.AddTrack(500, new MapPoint(0, 0), new MapPoint(500, 0));
        var east = b.AddTrack(1000, new MapPoint(500, 0), new MapPoint(1500, 0));
        b.AddJunction(west, TrackEnd.End, new[] { (siding, TrackEnd.Start), (spur, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(spur, TrackEnd.Start, new[] { (main, TrackEnd.Start) }, new MapPoint(0, 0));
        b.AddJunction(east, TrackEnd.Start, new[] { (siding, TrackEnd.End), (main, TrackEnd.End) }, new MapPoint(500, 0));
        b.SetYard(siding, Yard, siding: true);
        var g = b.Build();
        var request = EastBound(west, east);
        request.AllowReversals = true;
        var route = new Router(g).Find(request);
        Assert.NotNull(route);
        Assert.Equal(0, route.Reversals);
        Assert.Contains(route.Legs.SelectMany(l => l.Pieces), p => p.Track == siding);
        // At the price before, it did reverse.
        request.SidingPenalty = 1000;
        var before = new Router(g).Find(request);
        Assert.NotNull(before);
        Assert.Equal(1, before.Reversals);
    }

    [Fact]
    public void ATrainBoundForTheYardMayUseItsCarTracks()
    {
        var (g, west, _, _, east, entry) = Loop(mainLength: 800, eastInYard: true);
        var route = new Router(g).Find(EastBound(west, east));
        Assert.NotNull(route);
        Assert.Equal(0, BranchTaken(route, entry));
    }

    [Fact]
    public void ATrainLeavingTheYardMayUseItsCarTracks()
    {
        var (g, west, _, _, east, entry) = Loop(mainLength: 800, westInYard: true);
        var route = new Router(g).Find(EastBound(west, east));
        Assert.NotNull(route);
        Assert.Equal(0, BranchTaken(route, entry));
    }

    [Fact]
    public void ACarTrackThatIsTheGoalIsReachedDirectly()
    {
        var (g, west, siding, _, _, entry) = Loop(mainLength: 800);
        var request = EastBound(west, siding);
        request.Goal = new TrackPosition(siding, 250);
        var route = new Router(g).Find(request);
        Assert.NotNull(route);
        Assert.Equal(0, BranchTaken(route, entry));
        Assert.Equal(850 + 250, route.Length, 6);
    }

    [Fact]
    public void TheGraphKnowsEachTracksYard()
    {
        var (g, west, siding, main, _, _) = Loop(mainLength: 800);
        Assert.Equal(Yard, g.YardOf(siding));
        Assert.True(g.IsSiding(siding));
        Assert.Equal(-1, g.YardOf(main));
        Assert.False(g.IsSiding(main));
        Assert.False(g.IsSiding(west));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrackGraphBuilder().SetYard(0, 0, true));
    }

    [Theory]
    [InlineData("[Y]_[SM]_[A-07-L]", "SM", true)]
    [InlineData("[Y]_[HB]_[C-03-S]", "HB", true)]
    [InlineData("[Y]_[GF]_[C-02-LP]", "GF", true)]
    [InlineData("[Y]_[CS]_[P1]", "CS", true)]
    [InlineData("[Y]_[FF]_[--]", "FF", false)]
    [InlineData("[Y]_[CS]_[A-01-M]", "CS", false)]
    public void AYardTracksNameGivesItsStationAndWhetherCarsStandThere(string name, string station, bool carTrack)
    {
        Assert.True(YardTrackName.TryReadStation(name, out var s, out var c));
        Assert.Equal(station, s);
        Assert.Equal(carTrack, c);
    }

    [Theory]
    [InlineData("[track t 12]")]
    [InlineData("[#] Road 86")]
    [InlineData("[Y]_[#Y]_[#S-#N-#T]")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherTracksAreNoYards(string? name)
    {
        Assert.False(YardTrackName.TryReadStation(name!, out _, out _));
    }
}
