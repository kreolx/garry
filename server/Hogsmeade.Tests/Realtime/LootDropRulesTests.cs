using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class LootDropRulesTests
{
    [Fact]
    public void Constants_MatchDocumentedLootRules()
    {
        Assert.Equal(90, SimulationBackgroundService.LootDropChancePercent);
        Assert.Equal(75, SimulationBackgroundService.LootPotionChancePercent);
        Assert.Equal(600_000, SimulationBackgroundService.LootLifetimeMs);
        Assert.Equal(3_000, SimulationBackgroundService.DownedRespawnMs);
        Assert.Equal(20, SimulationBackgroundService.DownedHealthPercent);
        Assert.Equal(0.5, SimulationBackgroundService.ShieldDamageReduction);
        Assert.Equal(64, SimulationBackgroundService.SpawnPointsPerChunk);
        Assert.Equal(30, SimulationBackgroundService.MobsPerChunkMin);
        Assert.Equal(50, SimulationBackgroundService.MobsPerChunkMax);
    }

    [Fact]
    public void ResolveLootDrop_RespectsDropChanceAndKindChanceBoundaries()
    {
        Assert.Null(RealtimeCommandProcessor.ResolveLootDrop(90, 0));
        Assert.Null(RealtimeCommandProcessor.ResolveLootDrop(99, 0));

        Assert.Equal("mana_potion", RealtimeCommandProcessor.ResolveLootDrop(0, 0));
        Assert.Equal("mana_potion", RealtimeCommandProcessor.ResolveLootDrop(24, 74));
        Assert.Equal("galleon", RealtimeCommandProcessor.ResolveLootDrop(0, 75));
        Assert.Equal("galleon", RealtimeCommandProcessor.ResolveLootDrop(24, 99));

        Assert.Throws<ArgumentOutOfRangeException>(() => RealtimeCommandProcessor.ResolveLootDrop(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RealtimeCommandProcessor.ResolveLootDrop(100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => RealtimeCommandProcessor.ResolveLootDrop(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RealtimeCommandProcessor.ResolveLootDrop(0, 100));
    }
}
