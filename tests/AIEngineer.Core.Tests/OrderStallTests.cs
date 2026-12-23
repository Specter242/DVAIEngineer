using AIEngineer.Core.Driving;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class OrderStallTests
{
    private readonly Waypoint first = new(new TrackPosition(0, 1)), second = new(new TrackPosition(0, 1));
    private readonly OrderStall stall = new(120);

    [Fact]
    public void ExpiresOnceAnOrderIsStuckForTheWholeLimit()
    {
        Assert.False(stall.Expired(first, true, 10));
        Assert.False(stall.Expired(first, true, 129));
        Assert.True(stall.Expired(first, true, 130));
        Assert.False(stall.Expired(first, true, 131));
        Assert.True(stall.Expired(first, true, 251));
    }

    [Fact]
    public void AnotherOrderOrTheTroubleClearingStartsAfresh()
    {
        stall.Expired(first, true, 0);
        Assert.False(stall.Expired(second, true, 200));
        Assert.False(stall.Expired(second, false, 210));
        Assert.False(stall.Expired(second, true, 400));
        stall.Reset();
        Assert.False(stall.Expired(second, true, 600));
        Assert.True(stall.Expired(second, true, 720));
    }

    [Fact]
    public void AnUnsureTickNeitherStartsNorEndsTheCount()
    {
        Assert.False(stall.Expired(first, false, 0, unsure: true));
        Assert.False(stall.Expired(first, true, 100));
        Assert.False(stall.Expired(first, false, 150, unsure: true));
        Assert.True(stall.Expired(first, true, 220));
        Assert.False(stall.Expired(first, false, 500, unsure: true));
    }
}
