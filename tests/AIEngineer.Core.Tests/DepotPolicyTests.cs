using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class DepotPolicyTests
{
    [Theory]
    [InlineData("MF-WI-01-X", "WI")]
    [InlineData("WI-A-03-X", "WI")]
    [InlineData("IME-NEI-02-X", "NEI")]
    [InlineData("NEI-A-05-X", "NEI")]
    public void SupportsLegacyAndCurrentInterchangeYards(string track, string expected)
    {
        Assert.Equal(expected, DepotPolicy.Yard(track, out var interchange));
        Assert.True(interchange);
    }

    [Theory]
    [InlineData("B-A-01-X")]
    [InlineData("HB-A-12-SP")]
    [InlineData("HB-A-12-LP")]
    [InlineData("HB-X-10-UNKNOWN")]
    [InlineData("#Y-#S-01-#T")]
    [InlineData("MF--02-S")]
    [InlineData("MF")]
    public void RejectsUnsupportedTracks(string id)
    {
        Assert.Null(DepotPolicy.Yard(id, out var interchange));
        Assert.False(interchange);
    }

    [Fact]
    public void ContractsWithinAStationAreLocalMoves()
    {
        var pickups = DepotPolicy.Yard("MF-A-01-S", out var added);
        var delivery = DepotPolicy.Yard("MF-C-10-O", out _);
        Assert.False(added);
        var route = new[] { pickups, delivery };
        Assert.True(new DepotPolicy("MF", null, DepotWork.Shunting).Allows(route, false, false));
        Assert.False(new DepotPolicy("MF", "HB", DepotWork.Freight).Allows(route, false, false));
        Assert.False(new DepotPolicy("MF", null, DepotWork.None).Allows(route, false, false));
    }

    [Fact]
    public void RequireAllEndpointsIncludingHomeAndAllPermissions()
    {
        var policy = new DepotPolicy("MF", "HB", DepotWork.Freight);
        Assert.True(policy.Allows(new[] { "HB", "MF" }, false, false));
        Assert.False(policy.Allows(new[] { "MF", "FF", "HB" }, false, false));
        Assert.False(policy.Allows(new[] { "MF", "HB" }, true, false));
        Assert.False(policy.Allows(new[] { "HB", "HB" }, false, false));
        Assert.False(policy.Allows(new[] { "MF", null! }, false, false));
        Assert.False(policy.Allows(Array.Empty<string>(), false, false));
        var local = new DepotPolicy("MF", "HB", DepotWork.Shunting);
        Assert.False(local.Allows(new[] { "HB", "HB" }, true, false));
        Assert.False(local.Allows(new[] { "MF", "HB" }, false, false));
        Assert.True(local.Allows(new[] { "MF", "MF" }, true, false));
    }

    [Fact]
    public void FreightDoesNotAuthorizeInterchange()
    {
        var trip = new[] { "WI", "MF" };
        Assert.False(new DepotPolicy("MF", "WI", DepotWork.Freight | DepotWork.Shunting).Allows(trip, false, true));
        var interchange = new DepotPolicy("MF", "WI", DepotWork.Interchange);
        Assert.True(interchange.Allows(trip, false, true));
        Assert.False(interchange.Allows(trip, true, true));
        Assert.True(new DepotPolicy("MF", "WI", DepotWork.Interchange | DepotWork.Shunting).Allows(trip, true, true));
    }

    [Fact]
    public void CanceledManualRunProtectsEveryBookletUntilItLeavesTheActiveList()
    {
        var claims = new DepotClaims();
        claims.KeepManual(new[] { "A", "B" }, new[] { "C", "D" });
        claims.Retain(new HashSet<string> { "A", "B", "C", "E" });
        foreach (var id in new[] { "A", "B", "C" })
            Assert.False(claims.TryReserve(id, true, false));
        Assert.True(claims.TryReserve("D", true, false));
        Assert.True(claims.TryReserve("E", true, false));
    }

    [Fact]
    public void ClaimsRequireAcceptanceRespectManualQueuesAndPreventRetries()
    {
        var claims = new DepotClaims();
        Assert.False(claims.TryReserve("A", false, false));
        Assert.False(claims.TryReserve("A", true, true));
        Assert.True(claims.TryReserve("A", true, false));
        Assert.False(claims.TryReserve("A", true, false));
        claims.Retain(new HashSet<string> { "A", "B" });
        Assert.False(claims.TryReserve("A", true, false));
        Assert.True(claims.TryReserve("B", true, false));
        claims.Rejected("B");
        Assert.True(claims.TryReserve("B", true, false));
        claims.Retain(new HashSet<string> { "B" });
        Assert.True(claims.TryReserve("A", true, false));
        Assert.False(claims.TryReserve("B", true, false));
    }
}
