using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.Realtime;

public sealed class WorldChunkCacheWireTests
{
    [Fact]
    public void CreateWireChunk_FitsChunkEnvelopeLimit_AcrossDistrictGrid_AndPreservesCollisionsAndInteriors()
    {
        var generator = new ChunkGenerator();
        var maxChunkEnvelopeBytes = new RealtimeOptions().ChunkMaxEnvelopeBytes;
        var maxSize = 0;

        for (var dx = -1; dx < 5; dx++)
        {
            for (var dy = -1; dy < 4; dy++)
            {
                var district = new DistrictKey(dx, dy);
                var (ox, oy) = WorldMath.DistrictOriginChunk(district);
                for (var cx = ox - 1; cx < ox + 5; cx++)
                {
                    for (var cy = oy - 1; cy < oy + 5; cy++)
                    {
                        var baseChunk = generator.Generate(20261214L, 1, cx, cy);
                        var wire = WorldChunkCache.CreateWireChunk(baseChunk);
                        var envelope = new Envelope
                        {
                            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                            Type = MessageType.ChunkDescriptor,
                            Sequence = 1,
                            RequestId = Guid.NewGuid().ToString("D"),
                            Payload = wire.ToByteString(),
                        };

                        var size = envelope.CalculateSize();
                        maxSize = Math.Max(maxSize, size);
                        Assert.True(size <= maxChunkEnvelopeBytes, $"Chunk ({cx},{cy}) envelope is {size} bytes (> {maxChunkEnvelopeBytes}).");
                        Assert.Equal(baseChunk.Collisions.Count, wire.Collisions.Count);
                        Assert.Equal(baseChunk.Interiors.Count, wire.Interiors.Count);
                        Assert.All(wire.Decor, d => Assert.Null(d.Collision));
                        Assert.All(wire.Interiors.SelectMany(i => i.Decor), d => Assert.Null(d.Collision));
                    }
                }
            }
        }

        Assert.True(maxSize > 16 * 1024);
    }
}
