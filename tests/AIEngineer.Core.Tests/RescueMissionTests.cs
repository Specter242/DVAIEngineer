using AIEngineer.Core.Driving;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class RescueMissionTests
{
    private static RescueMission Start() => new(new Waypoint(new TrackPosition(1, 5), WaypointAction.Couple) { PickupOwner = 17 });
    private static Waypoint Home() => new(new TrackPosition(2, 10));

    [Fact]
    public void OnlyNamedStationaryTrainAtCouplingSpeed()
    {
        var trip = Start();
        Assert.True(trip.MayCouple(17, -0.8, 0));
        Assert.False(trip.MayCouple(19, 0, 0));
        Assert.False(trip.MayCouple(17, -1.1, 0));
        Assert.False(trip.MayCouple(17, 0, -0.2));
        Assert.False(trip.MayCouple(17, double.NaN, 0));
        Assert.False(trip.Joined(false));
        Assert.False(trip.Joined(true));
    }

    [Theory]
    [InlineData(OrderOutcome.None, false, false)]
    [InlineData(OrderOutcome.None, true, true)]
    [InlineData(OrderOutcome.NoCars, true, false)]
    [InlineData(OrderOutcome.NotCoupled, true, false)]
    [InlineData(OrderOutcome.Done, false, false)]
    public void LostOrFinishedPickupCannotBecomeHelper(OrderOutcome outcome, bool owns, bool noRoute)
    {
        var trip = Start();
        trip.Move.Outcome = outcome;
        Assert.False(trip.CheckMove(owns, noRoute));
        Assert.False(trip.MayCouple(17, 0, 0));
        Assert.False(trip.Joined(true));
    }

    [Fact]
    public void ReleaseRequiresExactJointBrakesStandAndLevelGround()
    {
        var trip = Start();
        Assert.False(trip.MayDetach(true, true, true, 0, 0));
        Assert.True(trip.Joined(true));
        Assert.False(trip.MayDetach(false, true, true, 0, 0));
        Assert.False(trip.MayDetach(true, false, true, 0, 0));
        Assert.False(trip.MayDetach(true, true, false, 0, 0));
        Assert.False(trip.MayDetach(true, true, true, -0.1, 0));
        Assert.False(trip.MayDetach(true, true, true, 0, -0.003));
        Assert.False(trip.MayDetach(true, true, true, 0, double.NaN));
        Assert.True(trip.MayDetach(true, true, true, 0, 0.001));
        Assert.False(trip.Detached(false, Home()));
        Assert.Equal(RescuePhase.Canceled, trip.Phase);
    }

    [Theory]
    [InlineData(3, -0.01, 4, true)]
    [InlineData(-3, 0.0101, 4, false)]
    [InlineData(0, 0, 0, false)]
    [InlineData(double.NaN, 0, 1, false)]
    [InlineData(1, double.NaN, 0, false)]
    [InlineData(0, 0, double.PositiveInfinity, false)]
    public void RequireKnownRailGradeWithinLimit(double x, double y, double z, bool allowed)
    {
        var trip = Start();
        Assert.True(trip.Joined(true));
        Assert.Equal(allowed, trip.MayDetach(true, true, true, 0, RescueMission.RailGrade(x, y, z)));
    }

    [Fact]
    public void TakeoverNeverResumesOrCuts()
    {
        var trip = Start();
        Assert.True(trip.Joined(true));
        trip.Cancel();
        Assert.False(trip.MayDetach(true, true, true, 0, 0));
        Assert.False(trip.Detached(true, Home()));
        Assert.False(trip.CheckMove(true, false));
    }

    [Fact]
    public void OnlyVerifiedSeparationStartsReturn()
    {
        var trip = Start();
        Assert.True(trip.CheckMove(true, false));
        Assert.True(trip.Joined(true));
        Assert.True(trip.Detached(true, Home()));
        Assert.False(trip.MayCouple(17, 0, 0));
        Assert.True(trip.CheckMove(true, false));
        trip.Move.Outcome = OrderOutcome.Done;
        Assert.True(trip.CheckMove(false, false));
        Assert.Equal(RescuePhase.Complete, trip.Phase);
    }
}
