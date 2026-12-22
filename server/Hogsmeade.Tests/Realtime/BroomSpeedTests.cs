using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class BroomSpeedTests
{
    private static readonly (string ItemId, long PriceGalleons, float SpeedMultiplier)[] ExpectedBrooms =
    [
        ("broom_oak", 40, 1.50f),
        ("broom_frost", 75, 1.65f),
        ("broom_emerald", 100, 1.80f),
        ("broom_nocturne", 140, 2.00f),
        ("broom_phoenix", 200, 2.25f),
    ];

    [Fact]
    public void ComputeMoveSpeed_AppliesBroomMultiplier()
    {
        Assert.Equal(200f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: false), 3);
        Assert.Equal(300f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true), 3);
    }

    [Fact]
    public void ComputeMoveSpeed_InactiveBroom_IgnoresBaseSpeedAndBroomId()
    {
        Assert.Equal(200f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: false, broomId: "broom_phoenix"), 3);
        Assert.Equal(0f, SimulationBackgroundService.ComputeMoveSpeed(0f, broomActive: false, broomId: "broom_frost"), 3);
    }

    [Theory]
    [InlineData("broom_oak", 1.50f)]
    [InlineData("broom_frost", 1.65f)]
    [InlineData("broom_emerald", 1.80f)]
    [InlineData("broom_nocturne", 2.00f)]
    [InlineData("broom_phoenix", 2.25f)]
    public void ComputeMoveSpeed_EachBroom_AppliesExactMultiplier(string broomId, float expectedMultiplier)
    {
        Assert.Equal(
            200f * expectedMultiplier,
            SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true, broomId: broomId),
            3);
    }

    [Fact]
    public void ComputeMoveSpeed_UnknownOrNullBroom_FallsBackToDefaultOakSpeed()
    {
        // Default Oak/fallback keeps the historical fixed multiplier (base 200 -> 300).
        Assert.Equal(300f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true, broomId: null), 3);
        Assert.Equal(300f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true, broomId: ""), 3);
        Assert.Equal(300f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true, broomId: "unknown_broom"), 3);
    }

    [Fact]
    public void Catalog_Definitions_MatchExactPricesAndSpeeds()
    {
        Assert.Equal(5, BroomSpeedCatalog.Definitions.Count);

        for (var i = 0; i < ExpectedBrooms.Length; i++)
        {
            var expected = ExpectedBrooms[i];
            var actual = BroomSpeedCatalog.Definitions[i];
            Assert.Equal(expected.ItemId, actual.ItemId);
            Assert.Equal(expected.PriceGalleons, actual.PriceGalleons);
            Assert.Equal(expected.SpeedMultiplier, actual.SpeedMultiplier, 5);
        }
    }

    [Fact]
    public void Catalog_Definitions_AreOrderedByAscendingPriceWithStrictlyIncreasingSpeed()
    {
        for (var i = 1; i < BroomSpeedCatalog.Definitions.Count; i++)
        {
            var previous = BroomSpeedCatalog.Definitions[i - 1];
            var current = BroomSpeedCatalog.Definitions[i];

            Assert.True(current.PriceGalleons > previous.PriceGalleons,
                $"{current.ItemId} price must exceed {previous.ItemId} price.");
            Assert.True(current.SpeedMultiplier > previous.SpeedMultiplier,
                $"{current.ItemId} speed must strictly exceed {previous.ItemId} speed.");
        }
    }

    [Fact]
    public void Catalog_DefaultSpeedMultiplier_IsOnePointFive()
    {
        Assert.Equal(1.5f, BroomSpeedCatalog.DefaultSpeedMultiplier, 5);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("broom_unknown")]
    public void Catalog_GetSpeedMultiplier_UnknownOrEmpty_ReturnsDefault(string? broomId)
    {
        Assert.Equal(BroomSpeedCatalog.DefaultSpeedMultiplier, BroomSpeedCatalog.GetSpeedMultiplier(broomId), 5);
    }
}
