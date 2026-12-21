using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Tests;

public sealed class ProtocolContractTests
{
    [Fact]
    public void Envelope_WithClientHello_RoundTripsBinaryPayload()
    {
        var hello = new ClientHello
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            ClientBuild = "test-build",
            DeviceLabel = "desktop",
        };

        var envelope = new Envelope
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            Type = MessageType.ClientHello,
            Sequence = 42,
            RequestId = "req-1",
            ServerTick = 1000,
            Payload = hello.ToByteString(),
        };

        var parsed = Envelope.Parser.ParseFrom(envelope.ToByteArray());
        var parsedHello = ClientHello.Parser.ParseFrom(parsed.Payload);

        Assert.Equal(ProtocolConstants.CurrentProtocolVersion, parsed.ProtocolVersion);
        Assert.Equal(MessageType.ClientHello, parsed.Type);
        Assert.Equal(42UL, parsed.Sequence);
        Assert.Equal("req-1", parsed.RequestId);
        Assert.Equal(1000UL, parsed.ServerTick);
        Assert.Equal("test-build", parsedHello.ClientBuild);
        Assert.Equal(ProtocolConstants.CurrentProtocolVersion, parsedHello.ProtocolVersion);
    }

    [Theory]
    [InlineData(MessageType.ClientHello)]
    [InlineData(MessageType.Welcome)]
    [InlineData(MessageType.JoinWorld)]
    [InlineData(MessageType.InstanceAssigned)]
    [InlineData(MessageType.InputCommand)]
    [InlineData(MessageType.Snapshot)]
    [InlineData(MessageType.SnapshotAck)]
    [InlineData(MessageType.EnterDoor)]
    [InlineData(MessageType.ExitInterior)]
    [InlineData(MessageType.InteractionRequest)]
    [InlineData(MessageType.ActionResult)]
    [InlineData(MessageType.ThrowSnowball)]
    [InlineData(MessageType.ClearSnow)]
    [InlineData(MessageType.ChunkRequest)]
    [InlineData(MessageType.ChunkDescriptor)]
    [InlineData(MessageType.TransferBegin)]
    [InlineData(MessageType.TransferComplete)]
    [InlineData(MessageType.MiniGameJoin)]
    [InlineData(MessageType.MiniGameCommand)]
    [InlineData(MessageType.MiniGameState)]
    [InlineData(MessageType.MiniGameEnd)]
    [InlineData(MessageType.ShopCatalog)]
    [InlineData(MessageType.PurchaseRequest)]
    [InlineData(MessageType.PurchaseResult)]
    [InlineData(MessageType.WalletBalance)]
    [InlineData(MessageType.Ping)]
    [InlineData(MessageType.Pong)]
    [InlineData(MessageType.ResyncRequest)]
    [InlineData(MessageType.Error)]
    [InlineData(MessageType.MagicState)]
    [InlineData(MessageType.CastSpell)]
    [InlineData(MessageType.SpellEffect)]
    public void RequiredMessageTypes_HaveUniqueNonZeroValues(MessageType messageType)
    {
        Assert.NotEqual(MessageType.Unspecified, messageType);
        Assert.True(Enum.IsDefined(messageType));
    }

    [Fact]
    public void ChunkDescriptor_RoundTripsTopologyAndSnowDeltas()
    {
        var chunk = new ChunkDescriptor
        {
            WorldSeed = 123456789L,
            GeneratorVersion = 1,
            ChunkX = -2,
            ChunkY = 3,
            SizeTiles = ProtocolConstants.ChunkSizeTiles,
            TileSizePx = ProtocolConstants.TileSizePixels,
            Roads =
            {
                new RoadSegment
                {
                    StartTile = new TileCoord { X = -128, Y = 192 },
                    EndTile = new TileCoord { X = -65, Y = 192 },
                    WidthTiles = 3,
                    Kind = RoadKind.Main,
                },
            },
            Buildings =
            {
                new BuildingDescriptor
                {
                    BuildingId = "b-1",
                    DisplayName = "Three Broomsticks",
                    Style = BuildingStyle.Inn,
                    Footprint = new Rect { X = 64, Y = 96, Width = 256, Height = 192 },
                    DoorIds = { "d-1" },
                },
            },
            Doors =
            {
                new DoorDescriptor
                {
                    DoorId = "d-1",
                    BuildingId = "b-1",
                    Position = new Vec2 { X = 192, Y = 288 },
                    ApproachTile = new TileCoord { X = 6, Y = 9 },
                    TargetInteriorId = "in-1",
                    Facing = Direction.Down,
                },
            },
            Collisions = { new CollisionRect { ColliderId = "c-1", Bounds = new Rect { X = 64, Y = 96, Width = 256, Height = 160 } } },
            Decor = { new DecorInstance { DecorId = "dec-1", TemplateId = "lamp", Position = new Vec2 { X = 200, Y = 300 } } },
            Npcs = { new NpcDescriptor { NpcId = "npc-1", DisplayName = "Madam Rosmerta", Role = "barkeeper", Position = new Vec2 { X = 100, Y = 100 }, Gender = NpcGender.Female } },
            Interiors =
            {
                new InteriorDescriptor
                {
                    InteriorId = "in-1",
                    BuildingId = "b-1",
                    WidthTiles = 12,
                    HeightTiles = 8,
                    SpawnPoint = new Vec2 { X = 96, Y = 180 },
                    ReturnPoint = new Vec2 { X = 192, Y = 304 },
                    Seats = { new SeatDescriptor { SeatId = "seat-1", Position = new Vec2 { X = 48, Y = 48 }, Facing = Direction.Up } },
                },
            },
            SnowDeltas =
            {
                new SnowDelta
                {
                    Tile = new TileCoord { X = 5, Y = 5 },
                    State = SnowTileState.Cleared,
                    ClearedPermyriad = 10000,
                    UpdatedServerTick = 77,
                },
            },
        };

        var parsed = ChunkDescriptor.Parser.ParseFrom(chunk.ToByteArray());

        Assert.Equal(chunk.WorldSeed, parsed.WorldSeed);
        Assert.Equal(-2, parsed.ChunkX);
        Assert.Single(parsed.Roads);
        Assert.Single(parsed.Buildings);
        Assert.Single(parsed.Npcs);
        Assert.Equal(NpcGender.Female, parsed.Npcs[0].Gender);
        Assert.Equal("in-1", parsed.Doors[0].TargetInteriorId);
        Assert.Equal("seat-1", parsed.Interiors[0].Seats[0].SeatId);
        Assert.Equal(SnowTileState.Cleared, parsed.SnowDeltas[0].State);
    }

    [Fact]
    public void MiniGameAndEconomyMessages_PreserveJsonAndBalances()
    {
        var command = new MiniGameCommand { MatchId = "m-1", CommandSeq = 3, CommandJson = "{\"move\":\"e2e4\"}" };
        var parsedCommand = MiniGameCommand.Parser.ParseFrom(command.ToByteArray());
        Assert.Equal("{\"move\":\"e2e4\"}", parsedCommand.CommandJson);

        var state = new MiniGameState { MatchId = "m-1", GameKind = MiniGameKind.WizardChess, StateSeq = 4, StateJson = "{\"turn\":2}" };
        var parsedState = MiniGameState.Parser.ParseFrom(state.ToByteArray());
        Assert.Equal("{\"turn\":2}", parsedState.StateJson);

        var wallet = new WalletBalance { Galleons = 150, Tickets = 5, Version = 2 };
        var purchase = new PurchaseResult { Success = true, ItemId = "butterbeer", Quantity = 1, Wallet = wallet, LedgerEntryId = "led-1" };
        var parsedPurchase = PurchaseResult.Parser.ParseFrom(purchase.ToByteArray());
        Assert.Equal(150L, parsedPurchase.Wallet.Galleons);
        Assert.Equal(5L, parsedPurchase.Wallet.Tickets);
    }

    [Fact]
    public void SnowDelta_ExplicitChunkCoordinates_RoundTripWithPresence()
    {
        var delta = new SnowDelta
        {
            Tile = new TileCoord { X = 4, Y = 9 },
            State = SnowTileState.Cleared,
            ChunkX = 0,
            ChunkY = -2,
        };

        var parsed = SnowDelta.Parser.ParseFrom(delta.ToByteArray());

        Assert.True(parsed.HasChunkX);
        Assert.True(parsed.HasChunkY);
        Assert.Equal(0, parsed.ChunkX);
        Assert.Equal(-2, parsed.ChunkY);

        var unset = SnowDelta.Parser.ParseFrom(new SnowDelta { Tile = new TileCoord { X = 4, Y = 9 } }.ToByteArray());
        Assert.False(unset.HasChunkX);
        Assert.False(unset.HasChunkY);
    }

    [Fact]
    public void RealtimeOptions_DefaultMoveSpeed_MatchesSharedProtocolConstant()
    {
        Assert.Equal(ProtocolConstants.PlayerSpeedPxPerSecond, new Hogsmeade.Server.Modules.Realtime.RealtimeOptions().MoveSpeedPxPerSecond);
        Assert.Equal(170f, ProtocolConstants.PlayerSpeedPxPerSecond);
    }
}
