using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class PostedSpeedTests
{
    private static double Mph(double mph) => mph * 1.609344 / 3.6;

    private static SpeedLimitProfile Post(int mph) => PostedSpeed.FromIntervals(100, [0f], [1f], [mph], [mph])!;

    [Fact]
    public void IntervalsBecomeOffsetsAndTheSlowerDirectionHolds()
    {
        var p = PostedSpeed.FromIntervals(200, [0f, 0.25f, 0.5f], [0.25f, 0.5f, 1f], [45, 45, 30], [45, 45, 25])!;
        Assert.Equal(2, p.Count);
        Assert.Equal(Mph(45), p.LimitAt(99), 6);
        Assert.Equal(Mph(25), p.LimitAt(101), 6);
    }

    [Fact]
    public void BrokenIntervalsAreRefused()
    {
        Assert.Null(PostedSpeed.FromIntervals(100, [], [], [], []));
        Assert.Null(PostedSpeed.FromIntervals(100, null, [1f], [10], [10]));
        Assert.Null(PostedSpeed.FromIntervals(100, [0f], [1f], [10, 20], [10]));
        Assert.Null(PostedSpeed.FromIntervals(100, [0f], [0.9f], [10], [10]));
        Assert.Null(PostedSpeed.FromIntervals(100, [0f, 0.6f], [0.5f, 1f], [10, 10], [10, 10]));
        Assert.Null(PostedSpeed.FromIntervals(100, [0f], [1f], [0], [10]));
        Assert.Null(PostedSpeed.FromIntervals(100, [float.NaN], [1f], [10], [10]));
    }

    [Fact]
    public void TheLowerOfTwoProfilesHoldsEverywhere()
    {
        var low = SpeedLimitProfile.Lower(new([0, 50], [20, 5]), new([0, 30, 80], [10, 15, 3]));
        Assert.Equal(new double[] { 10, 15, 5, 3 }, new[] { 0.0, 30, 50, 80 }.Select(low.LimitAt));
        Assert.Equal(4, low.Count);
    }

    [Fact]
    public void AMapThatPostsNothingIsLeftAlone()
    {
        var b = new TrackGraphBuilder();
        b.AddTrack(100, new(0, 0), new(100, 0));
        var graph = b.Build();
        Assert.Same(graph, PostedSpeed.Apply(graph, new SpeedLimitProfile[1], new double[1]));
    }

    /// <summary>main - switch - main, with a second main or a siding on the other leg.</summary>
    private static TrackGraph Switch(int otherMph, double straightCap = double.PositiveInfinity, int mainMph = 45)
    {
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(500, new(0, 0), new(500, 0));
        var through = b.AddTrack(24, new(500, 0), new(524, 0), new SpeedLimitProfile([0], [straightCap]));
        var diverging = b.AddTrack(24, new(500, 0), new(524, 3));
        var east = b.AddTrack(500, new(524, 0), new(1024, 0));
        var other = b.AddTrack(300, new(524, 3), new(824, 3));
        b.AddJunction(west, TrackEnd.End, [(diverging, TrackEnd.Start), (through, TrackEnd.Start)], new(500, 0));
        b.Join(through, TrackEnd.End, east, TrackEnd.Start);
        b.Join(diverging, TrackEnd.End, other, TrackEnd.Start);
        return PostedSpeed.Apply(b.Build(), [Post(mainMph), Post(10), Post(10), Post(mainMph), Post(otherMph)], [0, 0, 0.15, 0, 0]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(45)] // a crossover to a second main: the straight leg is the line's
    public void OnlyTheLinesOwnLegKeepsTheLinesSpeed(int otherMph)
    {
        var graph = Switch(otherMph);
        Assert.Equal(Mph(45), graph.Limits(1).LimitAt(10), 6);
        Assert.Equal(Mph(10), graph.Limits(2).LimitAt(10), 6);
        Assert.Equal(Mph(otherMph), graph.Limits(4).LimitAt(10), 6);
    }

    [Fact]
    public void ACurvedLegAndAYardsLegStaySlow()
    {
        Assert.Equal(8, Switch(10, straightCap: 8).Limits(1).LimitAt(10), 6);
        Assert.Equal(Mph(10), Switch(10, mainMph: 10).Limits(1).LimitAt(10), 6);
    }

    [Fact]
    public void TheLineRunsOnOverSwitchesOneAfterAnother()
    {
        var b = new TrackGraphBuilder();
        var west = b.AddTrack(500, new(0, 0), new(500, 0));
        var a = b.AddTrack(24, new(500, 0), new(524, 0));
        var aSide = b.AddTrack(24, new(500, 0), new(524, 3));
        var c = b.AddTrack(24, new(524, 0), new(548, 0));
        var cSide = b.AddTrack(24, new(524, 0), new(548, -3));
        var east = b.AddTrack(500, new(548, 0), new(1048, 0));
        b.AddJunction(west, TrackEnd.End, [(a, TrackEnd.Start), (aSide, TrackEnd.Start)], new(500, 0));
        b.AddJunction(a, TrackEnd.End, [(c, TrackEnd.Start), (cSide, TrackEnd.Start)], new(524, 0));
        b.Join(c, TrackEnd.End, east, TrackEnd.Start);
        var graph = PostedSpeed.Apply(b.Build(), [Post(45), Post(10), Post(10), Post(10), Post(10), Post(35)], [0, 0, 0.15, 0, 0.15, 0]);
        Assert.Equal(Mph(35), graph.Limits(a).LimitAt(0), 6);
        Assert.Equal(Mph(35), graph.Limits(c).LimitAt(0), 6);
        Assert.Equal(Mph(10), graph.Limits(aSide).LimitAt(0), 6);
        Assert.Equal(Mph(10), graph.Limits(cSide).LimitAt(0), 6);
    }
}
