using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class ServiceAuthorizationTests
{
    [Theory]
    [InlineData(ServicePolicy.Manual, true)]
    [InlineData(ServicePolicy.Confirm, false)]
    [InlineData((ServicePolicy)99, true)]
    public void CannotSpendWithoutConsent(ServicePolicy policy, bool confirm)
    {
        var auth = new ServiceAuthorization(policy, 100, 50, 10);
        Assert.Equal(ServiceDecision.Refused, auth.Check(10, true, 50, 50, confirm));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5001, 1)]
    [InlineData(100, 100.001)]
    [InlineData(100, -1)]
    [InlineData(100, 0)]
    [InlineData(100, double.NaN)]
    [InlineData(100, double.PositiveInfinity)]
    public void RejectsUnsafeLimitsAndPrices(int limit, double amount)
    {
        var auth = new ServiceAuthorization(ServicePolicy.Automatic, limit, amount, 1);
        Assert.Equal(ServiceDecision.Refused, auth.Check(2, true, amount, 0, false));
    }

    [Theory]
    [InlineData(40, true, 10, 10)]
    [InlineData(9, true, 10, 10)]
    [InlineData(11, false, 10, 10)]
    [InlineData(11, true, 9, 9)]
    [InlineData(11, true, 10, 11)]
    [InlineData(11, true, 10, double.NaN)]
    public void ChangedQuoteOrBadClockPermanentlyDisarms(double now, bool same, double total, double cash)
    {
        var auth = new ServiceAuthorization(ServicePolicy.Automatic, 100, 10, 10);
        Assert.Equal(ServiceDecision.Waiting, auth.Check(10, true, 10, 0, false));
        Assert.Equal(ServiceDecision.Refused, auth.Check(now, same, total, cash, false));
        Assert.Equal(ServiceDecision.Refused, auth.Check(12, true, 10, 10, false));
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(100)]
    public void AutomaticNeverUsesPreexistingDeposits(double cash)
    {
        var auth = new ServiceAuthorization(ServicePolicy.Automatic, 100, 100, 10);
        Assert.Equal(ServiceDecision.Refused, auth.Check(11, true, 100, cash, false));
    }

    [Fact]
    public void AutomaticWaitsForExactDepositAndBuysOnce()
    {
        var auth = new ServiceAuthorization(ServicePolicy.Automatic, 100, 100, 10);
        Assert.Equal(ServiceDecision.Waiting, auth.Check(11, true, 100, 0, false));
        Assert.Equal(ServiceDecision.Waiting, auth.Check(12, true, 100, 99, false));
        Assert.Equal(ServiceDecision.BuyOnce, auth.Check(13, true, 100, 100, false));
        Assert.Equal(ServiceDecision.Refused, auth.Check(14, true, 100, 100, true));
    }

    [Fact]
    public void ConfirmRequiresFullDepositAtButtonPress()
    {
        var auth = new ServiceAuthorization(ServicePolicy.Confirm, 100, 35, 10);
        Assert.Equal(ServiceDecision.Refused, auth.Check(11, true, 35, 34, true));
        auth = new ServiceAuthorization(ServicePolicy.Confirm, 100, 35, 12);
        Assert.Equal(ServiceDecision.BuyOnce, auth.Check(12, true, 35, 35, true));
        Assert.Equal(ServiceDecision.Refused, auth.Check(12, true, 35, 35, true));
    }
}
