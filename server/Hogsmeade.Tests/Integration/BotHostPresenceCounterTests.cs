using System.Text.Json;
using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Integration;

public sealed class BotHostPresenceCounterTests
{
    [Fact]
    public void Count_WithEmptySet_ReturnsAllActiveAsHuman()
    {
        var count = BotHostPresenceCounter.Count(["human-1", "human-2"], new HashSet<string>(StringComparer.Ordinal));

        Assert.Equal(new BotHostPresenceCount(2, 0, 2), count);
    }

    [Fact]
    public void Count_WithNoActivePlayers_ReturnsZeros()
    {
        var count = BotHostPresenceCounter.Count([], new HashSet<string>(StringComparer.Ordinal) { "bot-1" });

        Assert.Equal(new BotHostPresenceCount(0, 0, 0), count);
    }

    [Fact]
    public void Count_WithDuplicateIds_DoesNotInflateCounts()
    {
        var synthetic = new HashSet<string>(StringComparer.Ordinal) { "bot-1", "bot-1", "bot-2" };

        var count = BotHostPresenceCounter.Count(["human-1", "human-1", "bot-1"], synthetic);

        Assert.Equal(new BotHostPresenceCount(2, 1, 1), count);
    }

    [Fact]
    public void Count_WithMixedHumansAndBots_SplitsCounts()
    {
        var synthetic = new HashSet<string>(StringComparer.Ordinal) { "bot-1", "bot-2", "offline-bot" };

        var count = BotHostPresenceCounter.Count(["human-1", "bot-1", "human-2", "bot-2"], synthetic);

        Assert.Equal(new BotHostPresenceCount(4, 2, 2), count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "botPlayerIds": null }""")]
    [InlineData("""{ "botPlayerIds": "bot-1" }""")]
    [InlineData("""{ "botPlayerIds": [1] }""")]
    [InlineData("""{ "botPlayerIds": [""] }""")]
    [InlineData("""{ "botPlayerIds": [" bot-1"] }""")]
    [InlineData("""{ "botPlayerIds": ["bad\nid"] }""")]
    public void TryParseBotPlayerIds_WithInvalidPayload_ReturnsFalse(string json)
    {
        using var document = JsonDocument.Parse(json);

        var parsed = BotHostPresenceCounter.TryParseBotPlayerIds(document.RootElement, out _);

        Assert.False(parsed);
    }

    [Fact]
    public void TryParseBotPlayerIds_WithTooManyEntries_ReturnsFalse()
    {
        var ids = Enumerable.Range(0, BotHostPresenceCounter.MaxBotPlayerIds + 1)
            .Select(i => $"\"bot-{i}\"");
        using var document = JsonDocument.Parse($$"""{ "botPlayerIds": [{{string.Join(",", ids)}}] }""");

        var parsed = BotHostPresenceCounter.TryParseBotPlayerIds(document.RootElement, out _);

        Assert.False(parsed);
    }

    [Fact]
    public void TryParseBotPlayerIds_WithOversizedId_ReturnsFalse()
    {
        var oversized = new string('a', BotHostPresenceCounter.MaxPlayerIdLength + 1);
        using var document = JsonDocument.Parse($$"""{ "botPlayerIds": ["{{oversized}}"] }""");

        var parsed = BotHostPresenceCounter.TryParseBotPlayerIds(document.RootElement, out _);

        Assert.False(parsed);
    }

    [Fact]
    public void TryParseBotPlayerIds_WithDuplicatesAndValidIds_Deduplicates()
    {
        using var document = JsonDocument.Parse("""{ "botPlayerIds": ["bot-1", "bot-1", "bot-2"] }""");

        var parsed = BotHostPresenceCounter.TryParseBotPlayerIds(document.RootElement, out var ids);

        Assert.True(parsed);
        Assert.Equal(2, ids.Count);
        Assert.Contains("bot-1", ids);
        Assert.Contains("bot-2", ids);
    }
}
