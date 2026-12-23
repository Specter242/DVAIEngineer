using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class FleetWatchTests
{
    [Fact]
    public void PressureChangesDoNotResetTheWaitClock()
    {
        var fleet = new FleetWatch();
        fleet.Observe(12, EngineerReason.Air, "Charging 2 bar", false, false, true, false);
        fleet.Observe(311, EngineerReason.Air, "Charging 3 bar", false, false, true, false);
        Assert.Equal(FleetState.Waiting, fleet.State);
        Assert.Equal(299, fleet.Elapsed(311));
        fleet.Observe(312, EngineerReason.Air, "Charging 4 bar", false, false, true, false);
        Assert.True(fleet.NeedsAttention);
        fleet.Observe(313, EngineerReason.None, "Driving", false, false, false, false);
        Assert.Equal(FleetState.Running, fleet.State);
        Assert.False(fleet.NeedsAttention);
    }

    [Fact]
    public void CouplingMissPersistsUntilReviewedAndCannotHideAnActiveFault()
    {
        var fleet = new FleetWatch();
        fleet.Observe(100, EngineerReason.CouplingFailed, "Miss at HB", false, false, true, false);
        fleet.Observe(101, EngineerReason.None, "Driving", false, false, false, false);
        Assert.True(fleet.NeedsAttention);
        Assert.Equal("Miss at HB", fleet.Incident);
        Assert.Equal(11, fleet.Elapsed(111));
        fleet.Observe(112, EngineerReason.OffTrack, "Derailed", false, false, true, false);
        fleet.Acknowledge();
        Assert.True(fleet.NeedsAttention);
        Assert.False(fleet.HasIncident);
        fleet.Reset();
        Assert.False(fleet.NeedsAttention);
        Assert.Equal(FleetState.Available, fleet.State);
    }

    [Fact]
    public void DeliberateWaitsNeverEscalateAndWarehouseNeedsThePlayer()
    {
        var fleet = new FleetWatch();
        fleet.Observe(1, EngineerReason.ScheduledWait, "Waiting", false, false, true, false);
        fleet.Observe(901, EngineerReason.ScheduledWait, "Waiting", false, false, true, false);
        Assert.False(fleet.NeedsAttention);
        fleet.Observe(902, EngineerReason.WaitImpossible, "Car gone", false, false, true, false);
        Assert.True(fleet.NeedsAttention);
        fleet.Observe(910, EngineerReason.None, "Hold", true, true, true, false);
        fleet.Observe(1510, EngineerReason.None, "Hold", true, true, true, false);
        Assert.Equal(FleetState.Waiting, fleet.State);
        fleet.Observe(1511, EngineerReason.None, "Warehouse", false, true, true, false);
        Assert.True(fleet.NeedsAttention);
        Assert.Equal(0, fleet.Elapsed(1511));
        fleet.Observe(1512, EngineerReason.None, "Done", false, false, true, true);
        Assert.Equal(FleetState.Available, fleet.State);
    }
}
