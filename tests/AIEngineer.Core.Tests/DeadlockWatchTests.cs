using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class DeadlockWatchTests
{
    private readonly DeadlockWatch watch = new();
    private readonly List<int[]> alerts = new();
    private double time;

    private void Observe(Dictionary<int, int> waits, double seconds)
    {
        var end = time + seconds;
        for (; time < end; time += 0.5)
            watch.Observe(waits, time, cycle => alerts.Add(cycle.ToArray()));
    }

    [Fact]
    public void ThreeTrainCycleWarnsOnceAndExcludesTrainsQueuedBehindIt()
    {
        var waits = new Dictionary<int, int> { [8] = 7, [7] = 2, [1] = 2, [2] = 3, [3] = 1 };
        Observe(waits, DeadlockWatch.CycleSeconds);
        Assert.Empty(alerts);
        Observe(waits, 100);
        var cycle = Assert.Single(alerts);
        Assert.Equal(3, cycle.Length);
        Assert.Equal(new[] { 1, 2, 3 }, cycle.OrderBy(i => i));
        for (var i = 0; i < cycle.Length; i++)
            Assert.Equal(waits[cycle[i]], cycle[(i + 1) % cycle.Length]);
    }

    [Fact]
    public void OccupiedExitAndUnidentifiedCarsAreNotCircularWaits()
    {
        var waits = new Dictionary<int, int> { [1] = 2, [2] = 3, [3] = 99, [4] = -2, [5] = 5, [6] = 3 };
        Observe(waits, 120);
        Assert.Empty(alerts);
        // The last driver now needs the first driver's track. Only now did a cycle form.
        waits[3] = 1;
        Observe(waits, DeadlockWatch.CycleSeconds);
        Assert.Empty(alerts);
        Observe(waits, 1);
        Assert.Single(alerts);
        waits.Remove(2);
        Observe(waits, 2);
        waits[2] = 3;
        Observe(waits, DeadlockWatch.CycleSeconds);
        Assert.Single(alerts);
        Observe(waits, 1);
        Assert.Equal(2, alerts.Count);
    }

    [Fact]
    public void RoutineMeetHasTimeToYieldAndAnIndependentCycleStillWarns()
    {
        var waits = new Dictionary<int, int> { [0] = 1, [1] = 0, [2] = 3, [3] = 4, [4] = 2 };
        Observe(waits, DeadlockWatch.PairSeconds);
        Assert.Equal(3, Assert.Single(alerts).Length);
        Observe(waits, 1);
        Assert.Equal(2, alerts.Count);
        Assert.Equal(2, alerts[1].Length);
    }

    [Fact]
    public void LostReportsAndWorldResetRestartTheClock()
    {
        var waits = new Dictionary<int, int> { [1] = 2, [2] = 3, [3] = 1 };
        Observe(waits, DeadlockWatch.CycleSeconds);
        time += 30;
        Observe(waits, DeadlockWatch.CycleSeconds);
        watch.Reset();
        Observe(waits, DeadlockWatch.CycleSeconds);
        Assert.Empty(alerts);
        Observe(waits, 1);
        Assert.Single(alerts);
    }
}
