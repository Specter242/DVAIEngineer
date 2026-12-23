using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class EngineerHistoryTests
{
    [Fact]
    public void WrapKeepsNewestRowsAndReportsThemChronologically()
    {
        var log = new EngineerHistory();
        for (var i = 0; i < EngineerHistory.Capacity * 2 + 1; i++)
            log.Record(3600 + i, $"Event {i}");
        Assert.Equal(EngineerHistory.Capacity, log.Count);
        Assert.Empty(log.Line(-1));
        Assert.Empty(log.Line(log.Count));
        Assert.Same(log.Line(0), log.Line(0));
        var rows = log.Report("DE2").Split(Environment.NewLine);
        Assert.Equal("DE2", rows[0]);
        Assert.Equal(log.Count + 1, rows.Length);
        for (var i = 0; i < log.Count; i++)
        {
            Assert.Equal(log.Line(log.Count - 1 - i), rows[i + 1]);
            Assert.EndsWith($"Event {EngineerHistory.Capacity + 1 + i}", rows[i + 1]);
        }
    }

    [Fact]
    public void RepeatedReasonsIgnoreChangingReadoutsUntilCleared()
    {
        var log = new EngineerHistory();
        log.Observe(0, EngineerReason.None, "Driving");
        log.Observe(1, EngineerReason.Air, "Charging 1 bar");
        log.Observe(2, EngineerReason.Air, "Charging 2 bar");
        log.Observe(3, EngineerReason.None, "Driving");
        log.Observe(4, EngineerReason.Air, "Charging 3 bar");
        log.ResetReason();
        log.Observe(5, EngineerReason.Air, "Charging 4 bar");
        Assert.Equal(3, log.Count);
        Assert.Equal("00:00:01  Charging 1 bar", log.Line(2));
        Assert.Equal("00:00:05  Charging 4 bar", log.Line(0));
    }

    [Fact]
    public void TextIsBoundedAndCannotInsertRowsOrRichText()
    {
        var log = new EngineerHistory();
        log.Record(0, "");
        Assert.Equal(0, log.Count);
        log.Record(90061, "<b>\r\n" + new string('x', 500));
        Assert.StartsWith("25:01:01  ‹b›", log.Line(0));
        Assert.EndsWith("…", log.Line(0));
        Assert.True(log.Line(0).Length <= 250);
        Assert.DoesNotContain('\n', log.Line(0));
        Assert.DoesNotContain('\r', log.Line(0));
    }
}
