using AIEngineer.Core.Driving;
using AIEngineer.Core.Tracks;

namespace AIEngineer.Core.Tests;

public class AssignmentOrdersTests
{
    private static Waypoint Order() => new(new TrackPosition(1, 100));

    [Theory]
    [InlineData(AssignmentKind.None, AssignmentKind.Jobs, true, AssignmentAdmission.Start)]
    [InlineData(AssignmentKind.None, AssignmentKind.Sort, false, AssignmentAdmission.Start)]
    [InlineData(AssignmentKind.Jobs, AssignmentKind.Jobs, true, AssignmentAdmission.AppendJobs)]
    [InlineData(AssignmentKind.Jobs, AssignmentKind.Sort, true, AssignmentAdmission.Conflict)]
    [InlineData(AssignmentKind.Sort, AssignmentKind.Jobs, true, AssignmentAdmission.Conflict)]
    [InlineData(AssignmentKind.Sort, AssignmentKind.Sort, true, AssignmentAdmission.Conflict)]
    [InlineData(AssignmentKind.Sort, AssignmentKind.Jobs, false, AssignmentAdmission.Replace)]
    [InlineData(AssignmentKind.Jobs, AssignmentKind.Sort, false, AssignmentAdmission.Replace)]
    public void AdmissionRequiresPositionsBeforeChangingAnything(AssignmentKind current, AssignmentKind requested,
        bool queue, AssignmentAdmission expected)
    {
        Assert.Equal(AssignmentAdmission.PositionsUnknown, AssignmentOrders.Check(current, requested, queue, true));
        Assert.Equal(expected, AssignmentOrders.Check(current, requested, queue, false));
    }

    [Fact]
    public void BeforeAndAfterOrdersStayInPlaceWhenCanceled()
    {
        var engineer = new Engineer();
        var before = Order();
        var after = Order();
        engineer.Enqueue(before);
        var run = new AssignmentOrders();
        run.Attach(engineer, true);
        run.Later.Append(engineer, after);
        run.Queue(engineer, Order());
        Assert.Equal(AssignmentTurn.Wait, run.Turn(engineer));
        run.RemoveMine(engineer);
        Assert.Equal(new[] { before, after }, engineer.Queue);
        Assert.False(run.TakeOutcome(engineer, out _));
        Assert.True(engineer.Undo(after, null));
        Assert.Same(before, Assert.Single(engineer.Queue));
    }

    [Fact]
    public void OnlyIssuedMovesHaveOutcomesAndLaterOrdersWait()
    {
        var engineer = new Engineer();
        var run = new AssignmentOrders();
        run.Attach(engineer, false);
        run.Later.Append(engineer, Order());
        Assert.Equal(AssignmentTurn.Advance, run.Turn(engineer));
        var pickup = Order();
        run.Queue(engineer, pickup);
        run.PutFirst(engineer, Order());
        Assert.Equal(AssignmentTurn.Monitor, run.Turn(engineer));
        engineer.RemoveAt(0);
        Assert.False(run.TakeOutcome(engineer, out _));
        Assert.Same(pickup, engineer.Queue[0]);
        engineer.RemoveAt(0);
        Assert.True(run.TakeOutcome(engineer, out var done));
        Assert.Same(pickup, done);
        Assert.False(run.TakeOutcome(engineer, out _));
        Assert.Equal(AssignmentTurn.Advance, run.Turn(engineer));
        engineer.PutFirst(Order());
        Assert.Equal(AssignmentTurn.Interrupted, run.Turn(engineer));
        run.RemoveMine(engineer);
        Assert.Equal(2, engineer.Queue.Count);
    }

    [Fact]
    public void ReplacementRetainsHoldAndManualTakeoverInterrupts()
    {
        var engineer = new Engineer();
        engineer.Enqueue(Order());
        engineer.Pause();
        var run = new AssignmentOrders();
        run.Attach(engineer, false);
        Assert.Empty(engineer.Queue);
        Assert.Equal(AssignmentTurn.Wait, run.Turn(engineer));
        engineer.SetOff();
        Assert.Equal(AssignmentTurn.Interrupted, run.Turn(engineer));
    }
}
