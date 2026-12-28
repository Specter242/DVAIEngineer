using AIEngineer.Core.Multiplayer;
using Xunit;

namespace AIEngineer.Core.Tests;

public class HoldRequestTests
{
    [Fact]
    public void A_refused_hold_is_asked_for_again_until_the_train_comes_here()
    {
        Assert.True(HoldRequest.AskNow(keep: true, asked: false, simulatedHere: false, now: 0, lastAsked: 0));
        // Sent, not yet here: the answer may be on its way.
        Assert.False(HoldRequest.AskNow(true, true, false, 5, 0));
        // Still not here after a while: refused (another game held it), so ask again.
        Assert.True(HoldRequest.AskNow(true, true, false, HoldRequest.Every, 0));
        // Here: held; nothing more to ask.
        Assert.False(HoldRequest.AskNow(true, true, true, 100, 0));
        // Not working: never.
        Assert.False(HoldRequest.AskNow(false, false, false, 100, 0));
    }
}
