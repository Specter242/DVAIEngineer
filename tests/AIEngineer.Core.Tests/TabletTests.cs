using System.Text.Json;
using System.Text.RegularExpressions;
using AIEngineer.Core.Driving;

namespace AIEngineer.Core.Tests;

public class TabletTests
{
    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "")]
    [InlineData(2, "1")]
    [InlineData(3, "1,2")]
    [InlineData(5, "1,2")]
    [InlineData(6, "1,2,5")]
    [InlineData(40, "1,2,5")]
    public void QuantityCyclesBackToAll(int available, string expected)
    {
        int? count = null;
        foreach (var value in expected.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            count = MoveQuantity.Next(available, count);
            Assert.Equal(int.Parse(value), count);
        }
        Assert.Null(MoveQuantity.Next(available, count));
    }

    [Fact]
    public void TabletTranslationsMatchEnglish()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Languages");
        static Dictionary<string, string> Read(string file) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
        static string[] Arguments(string s) =>
            Regex.Matches(s, @"\{(\d+)").Select(m => m.Groups[1].Value).Order().ToArray();

        var english = Read(Path.Combine(folder, "en.json"));
        Assert.NotEmpty(english);
        foreach (var code in new[] { "cs", "pl", "ru", "zh", "ja", "ko" })
            Assert.True(File.Exists(Path.Combine(folder, code + ".json")), code);
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            var table = Read(file);
            Assert.Equal(english.Keys.Order(), table.Keys.Order());
            foreach (var (key, source) in english)
            {
                Assert.Equal(key, source);
                var translation = table[key];
                Assert.False(string.IsNullOrWhiteSpace(translation), $"{file} {key}");
                Assert.Equal(Arguments(source), Arguments(translation));
                _ = string.Format(translation, 5, "west");
            }
        }
    }
}
