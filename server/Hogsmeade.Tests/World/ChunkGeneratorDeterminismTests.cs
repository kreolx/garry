using Google.Protobuf;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.World;

public sealed class ChunkGeneratorDeterminismTests
{
    private readonly ChunkGenerator _generator = new();

    [Fact]
    public void Generate_SameInputs_ProducesByteIdenticalDescriptor()
    {
        var first = _generator.Generate(987654321L, 3, -7, 12);
        var second = _generator.Generate(987654321L, 3, -7, 12);

        Assert.Equal(first.ToByteArray(), second.ToByteArray());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    [InlineData(-4, -4)]
    [InlineData(-5, 3)]
    [InlineData(1_000_000, -1_000_000)]
    [InlineData(33_000_000, -33_000_000)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void Generate_NegativeAndFarCoordinates_AreDeterministicAndWellFormed(int chunkX, int chunkY)
    {
        var first = _generator.Generate(42L, 1, chunkX, chunkY);
        var second = _generator.Generate(42L, 1, chunkX, chunkY);

        Assert.Equal(first.ToByteArray(), second.ToByteArray());
        Assert.Equal(chunkX, first.ChunkX);
        Assert.Equal(chunkY, first.ChunkY);
        Assert.Equal(WorldMath.ChunkSizeTiles, (int)first.SizeTiles);
        Assert.Equal(32, (int)first.TileSizePx);
        Assert.Equal(2, first.Roads.Count);
        var kind = WorldTopology.GetChunkKind(chunkX, chunkY);
        if (kind is WorldChunkKind.Forest or WorldChunkKind.CastleRuins)
        {
            Assert.Empty(first.Buildings);
            Assert.Empty(first.Interiors);
            Assert.Empty(first.Doors);
        }
        else
        {
            if (kind == WorldChunkKind.Village)
            {
                if (WorldTopology.IsVillageOriginChunk(chunkX, chunkY))
                {
                    Assert.Equal(4, first.Buildings.Count);
                }
                else
                {
                    Assert.InRange(first.Buildings.Count, 16, 40);
                }
            }
            else
            {
                Assert.InRange(first.Buildings.Count, 3, 4);
            }

            Assert.Equal(first.Buildings.Count, first.Interiors.Count);
            Assert.Equal(first.Buildings.Count, first.Doors.Count);
        }

        Assert.NotEmpty(first.Collisions);
    }

    [Fact]
    public void Generate_IsIndependentOfCallOrder()
    {
        var coordinates = new (int X, int Y)[]
        {
            (0, 0), (1, 0), (-1, 0), (0, -1), (-4, 4), (15, -9), (100, 100), (-100, -100),
        };

        var forward = coordinates.ToDictionary(c => c, c => _generator.Generate(777L, 2, c.X, c.Y).ToByteArray());
        var reversed = coordinates.Reverse().ToDictionary(c => c, c => _generator.Generate(777L, 2, c.X, c.Y).ToByteArray());

        foreach (var c in coordinates)
        {
            _generator.Generate(999L, 9, c.X, c.Y);
            var interleaved = _generator.Generate(777L, 2, c.X, c.Y).ToByteArray();
            Assert.Equal(forward[c], reversed[c]);
            Assert.Equal(forward[c], interleaved);
        }
    }

    [Fact]
    public async Task Generate_IsDeterministicAcrossParallelCalls()
    {
        var coordinates = Enumerable.Range(-40, 80).Select(i => (X: i, Y: -i * 3)).ToArray();
        var expected = coordinates.ToDictionary(c => c, c => _generator.Generate(2026L, 1, c.X, c.Y).ToByteArray());

        var actual = new byte[coordinates.Length][];
        await Task.WhenAll(coordinates.Select((c, index) => Task.Run(() =>
        {
            var localGenerator = new ChunkGenerator();
            actual[index] = localGenerator.Generate(2026L, 1, c.X, c.Y).ToByteArray();
        })));

        for (var i = 0; i < coordinates.Length; i++)
        {
            Assert.Equal(expected[coordinates[i]], actual[i]);
        }
    }

    [Fact]
    public void Generate_DifferentSeed_ChangesWorldContent()
    {
        var a = _generator.Generate(1L, 1, 2, 3);
        var b = _generator.Generate(2L, 1, 2, 3);

        Assert.NotEqual(a.ToByteArray(), b.ToByteArray());
        Assert.True(
            !a.Buildings.Select(x => x.DisplayName).SequenceEqual(b.Buildings.Select(x => x.DisplayName)) ||
            !a.Decor.Select(x => x.Position.X).SequenceEqual(b.Decor.Select(x => x.Position.X)));
    }

    [Fact]
    public void Generate_DifferentGeneratorVersion_ChangesWorldContent()
    {
        var v1 = _generator.Generate(55L, 1, 2, 3);
        var v2 = _generator.Generate(55L, 2, 2, 3);

        Assert.Equal(1u, v1.GeneratorVersion);
        Assert.Equal(2u, v2.GeneratorVersion);
        Assert.NotEqual(v1.ToByteArray(), v2.ToByteArray());
    }

    [Fact]
    public void Generate_BuildingAndDoorIds_AreStableByGlobalCoordinatesAcrossSeedsAndVersions()
    {
        var a = _generator.Generate(10L, 1, -3, 5);
        var b = _generator.Generate(99999L, 7, -3, 5);

        Assert.Equal(
            a.Buildings.Select(x => x.BuildingId).OrderBy(x => x, StringComparer.Ordinal),
            b.Buildings.Select(x => x.BuildingId).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(
            a.Doors.Select(x => x.DoorId).OrderBy(x => x, StringComparer.Ordinal),
            b.Doors.Select(x => x.DoorId).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(a.Buildings.Count, a.Buildings.Select(x => x.BuildingId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(a.Doors.Count, a.Doors.Select(x => x.DoorId).Distinct(StringComparer.Ordinal).Count());
    }
}
