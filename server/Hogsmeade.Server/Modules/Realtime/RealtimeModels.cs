using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class PlayerRuntimeState
{
    public required string PlayerId { get; init; }
    public required Guid AccountId { get; init; }
    public required string DisplayName { get; set; }
    public int Level { get; set; }
    public PlayerAppearance Appearance { get; set; } = new()
    {
        SkinId = PlayerAppearanceResolver.DefaultSkinId,
        RobeColor = PlayerAppearanceResolver.DefaultRobeColor,
        AccessoryId = PlayerAppearanceResolver.DefaultAccessoryId,
        ScarfColor = PlayerAppearanceResolver.DefaultScarfColor,
        HatColor = PlayerAppearanceResolver.DefaultHatColor,
        WandId = PlayerAppearanceResolver.DefaultWandId,
        ModelId = PlayerAppearanceResolver.DefaultModelId,
        BroomId = PlayerAppearanceResolver.DefaultBroomId,
    };

    public DistrictKey District { get; set; } = DistrictKey.Default;
    public string InstanceId { get; set; } = string.Empty;
    public string InteriorId { get; set; } = string.Empty;
    public Vector2 Position { get; set; }
    public Vector2 Velocity { get; set; }
    public Direction Direction { get; set; } = Direction.Down;
    public bool Moving { get; set; }
    public string SeatId { get; set; } = string.Empty;

    public ulong FencingSessionId { get; set; }
    public bool IsInTransit => PendingHandoff is not null;
    public PendingHandoffState? PendingHandoff { get; set; }
    public long NextHandoffAllowedAtMs { get; set; }

    public DistrictKey LastSafeDistrict { get; set; }
    public string LastSafeInstanceId { get; set; } = string.Empty;
    public Vector2 LastSafePosition { get; set; }
    public string LastSafeInteriorId { get; set; } = string.Empty;

    public ulong LastReceivedInputSeq { get; set; }
    public ulong LastProcessedInputSeq { get; set; }
    public bool RequireInputSeqReset { get; set; }
    public InputCommand? PendingInput { get; set; }
    public long LastInputAtMs { get; set; }
    public bool InteractPressed { get; set; }
    public bool BroomActive { get; set; }

    public ulong SnowballHits { get; set; }
    public ulong SnowballsThrown { get; set; }
    public long LastSnowballThrownAtMs { get; set; } = -1;
    public Dictionary<string, long> LastSpellCastAtMsBySpell { get; } = new(StringComparer.Ordinal);
    public long MeditationStartedAtMs { get; set; } = -1;
    public long MeditationEndsAtMs { get; set; }
    public Vector2 MeditationOrigin { get; set; }
    public double MeditationHealthAtStart { get; set; }
    public double MeditationManaAtStart { get; set; }
    public string MeditationEffectId { get; set; } = string.Empty;
    public long LastSpellCastReservationSeq { get; set; }
    public string ActiveWandId { get; set; } = "wand_rowan";
    public HashSet<string> MagicItems { get; } = new(StringComparer.Ordinal);
    public double ManaCurrent { get; set; } = 100.0;
    public double ManaMax { get; set; } = 100.0;
    public double ManaRegenerationPercentPerMinute { get; set; }
    public double HealthCurrent { get; set; } = 100.0;
    public double HealthMax { get; set; } = 100.0;
    public bool IsDowned => HealthCurrent <= 0;
    public long ShieldUntilMs { get; set; }
    public long DownedAtMs { get; set; }
    public Vector2 PushDirection { get; set; }
    public float PushSpeedPxPerSecond { get; set; }
    public float PushRemainingPx { get; set; }

    public ClearSnowHold? ActiveClearSnow { get; set; }
    public long LastSnowRewardAtMs { get; set; } = -1;
    public Dictionary<(int ChunkX, int ChunkY, int TileIndex), long> ClearedTileCycles { get; } = new();

    public ulong LastAckedSnapshotTick { get; set; }
    public string? ActiveMiniGameMatchId { get; set; }
    public string? LastFinalizedMiniGameMatchId { get; set; }
    public ulong LastMiniGameStateSeq { get; set; }
    public HashSet<string> DeliveredMiniGameEnds { get; } = new(StringComparer.Ordinal);

    public RealtimeSession? ActiveSession { get; set; }
    public long? DisconnectedAtMs { get; set; }
    public bool JoinedWorld { get; set; }
    public bool CheckpointDirty { get; set; } = true;
    public bool NeedsWorldSync { get; set; } = true;
    public object Gate { get; } = new();
    public object SnapshotGate { get; } = new();

    public HashSet<string> KnownPlayers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, PlayerSnapshotMarker> LastSentPlayers { get; } = new(StringComparer.Ordinal);
    public HashSet<string> KnownSnowballs { get; } = new(StringComparer.Ordinal);
    public HashSet<string> KnownEnemies { get; } = new(StringComparer.Ordinal);
    public HashSet<string> KnownLoot { get; } = new(StringComparer.Ordinal);
    public ulong LastSnapshotTick { get; set; }
    public SnowVersionTracker SeenSnowChunks { get; set; } = new(256);
    public bool ForceFullSnapshot { get; set; } = true;
    public List<PlayerRuntimeState> NearbyBuffer { get; } = new();
    public List<SnowDelta> SnowUpdateBuffer { get; } = new();
    public List<SnowballRuntimeState> SnowballBuffer { get; } = new();
    public HashSet<string> CurrentPlayerIdsBuffer { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CurrentSnowballIdsBuffer { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CurrentEnemyIdsBuffer { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CurrentLootIdsBuffer { get; } = new(StringComparer.Ordinal);
    public List<string> RemovedIdsBuffer { get; } = new();
    public List<string> RemovedSnowballIdsBuffer { get; } = new();
    public List<string> RemovedEnemyIdsBuffer { get; } = new();
    public List<string> RemovedLootIdsBuffer { get; } = new();

    public string SpaceKey => $"{InstanceId}|{InteriorId}";

    public PlayerState ToProto() => new()
    {
        PlayerId = PlayerId,
        DisplayName = DisplayName,
        Position = new Vec2 { X = Position.X, Y = Position.Y },
        Velocity = new Vec2 { X = Velocity.X, Y = Velocity.Y },
        Direction = Direction,
        Moving = Moving,
        Appearance = Appearance.Clone(),
        InteriorId = InteriorId,
        FencingSessionId = FencingSessionId,
        SnowballHits = SnowballHits,
        SnowballsThrown = SnowballsThrown,
        SeatId = SeatId,
        ManaCurrent = ManaCurrent,
        ManaMax = ManaMax,
        ManaRegenerationPercentPerMinute = ManaRegenerationPercentPerMinute,
        HealthCurrent = HealthCurrent,
        HealthMax = HealthMax,
        Level = Level >= 0 ? (uint)Level : 0u,
    };

    public void WriteToProto(PlayerState target)
    {
        target.PlayerId = PlayerId;
        target.DisplayName = DisplayName;
        target.Position ??= new Vec2();
        target.Position.X = Position.X;
        target.Position.Y = Position.Y;
        target.Velocity ??= new Vec2();
        target.Velocity.X = Velocity.X;
        target.Velocity.Y = Velocity.Y;
        target.Direction = Direction;
        target.Moving = Moving;
        target.Appearance ??= new PlayerAppearance();
        target.Appearance.SkinId = Appearance.SkinId;
        target.Appearance.RobeColor = Appearance.RobeColor;
        target.Appearance.AccessoryId = Appearance.AccessoryId;
        target.Appearance.ScarfColor = Appearance.ScarfColor;
        target.Appearance.HatColor = Appearance.HatColor;
        target.Appearance.WandId = Appearance.WandId;
        target.Appearance.ModelId = Appearance.ModelId;
        target.Appearance.BroomId = Appearance.BroomId;
        target.InteriorId = InteriorId;
        target.FencingSessionId = FencingSessionId;
        target.SnowballHits = SnowballHits;
        target.SnowballsThrown = SnowballsThrown;
        target.SeatId = SeatId;
        target.ManaCurrent = ManaCurrent;
        target.ManaMax = ManaMax;
        target.ManaRegenerationPercentPerMinute = ManaRegenerationPercentPerMinute;
        target.HealthCurrent = HealthCurrent;
        target.HealthMax = HealthMax;
        target.Level = Level >= 0 ? (uint)Level : 0u;
    }

    public PlayerSnapshotMarker ToMarker() => new(
        Position,
        Velocity,
        Direction,
        Moving,
        SeatId,
        SnowballHits,
        SnowballsThrown,
        InteriorId,
        FencingSessionId,
        Appearance.SkinId,
        Appearance.RobeColor,
        Appearance.AccessoryId,
        Appearance.ScarfColor,
        Appearance.HatColor,
        Appearance.WandId,
        Appearance.ModelId,
        Appearance.BroomId,
        ManaCurrent,
        ManaMax,
        ManaRegenerationPercentPerMinute,
        HealthCurrent,
        HealthMax,
        Math.Max(0, Level));
}

public readonly record struct PlayerSnapshotMarker(
    Vector2 Position,
    Vector2 Velocity,
    Direction Direction,
    bool Moving,
    string SeatId,
    ulong SnowballHits,
    ulong SnowballsThrown,
    string InteriorId,
    ulong FencingSessionId,
    string SkinId,
    string RobeColor,
    string AccessoryId,
    string ScarfColor,
    string HatColor,
    string WandId,
    string ModelId,
    string BroomId,
    double ManaCurrent,
    double ManaMax,
    double ManaRegenerationPercentPerMinute,
    double HealthCurrent,
    double HealthMax,
    int Level);

public readonly record struct PlayerSpatialSnapshot(
    PlayerRuntimeState Player,
    string PlayerId,
    string InteriorId,
    Vector2 Position);

public sealed record ClearSnowHold(
    int ChunkX,
    int ChunkY,
    int LocalX,
    int LocalY,
    long StartedAtMs,
    ulong InputSeq);

public sealed record PendingHandoffState(
    string TransferId,
    string TargetDistrictId,
    string TargetInstanceId,
    string EndpointUrl,
    string TransferToken,
    ulong NewFencingSessionId,
    long StartedAtMs);

public sealed class SnowballRuntimeState
{
    public required string SnowballId { get; init; }
    public required string OwnerPlayerId { get; init; }
    public required string InstanceId { get; init; }
    public required string InteriorId { get; init; }
    public Vector2 Position { get; set; }
    public Vector2 Velocity { get; init; }
    public ulong SpawnedServerTick { get; init; }
    public long ExpiresAtMs { get; init; }
    public float Radius { get; init; }

    public SnowballState ToProto() => new()
    {
        SnowballId = SnowballId,
        OwnerPlayerId = OwnerPlayerId,
        Position = new Vec2 { X = Position.X, Y = Position.Y },
        Velocity = new Vec2 { X = Velocity.X, Y = Velocity.Y },
        SpawnedServerTick = SpawnedServerTick,
    };
}

public sealed class LootRuntimeState
{
    public required string LootId { get; init; }
    public required string LootKind { get; init; }
    public Vector2 Position { get; init; }
    public ulong SpawnedServerTick { get; init; }
    public long ExpiresAtMs { get; init; }

    public LootDropState ToProto() => new()
    {
        LootId = LootId,
        LootKind = LootKind,
        Position = new Vec2 { X = Position.X, Y = Position.Y },
        SpawnedServerTick = SpawnedServerTick,
    };
}

public sealed class InstanceSimulation(string instanceId, DistrictKey district)
{
    public string InstanceId { get; } = instanceId;
    public DistrictKey District { get; } = district;
    public object Gate { get; } = new();
    public Dictionary<string, PlayerRuntimeState> Members { get; } = new(StringComparer.Ordinal);
    public List<SnowballRuntimeState> Snowballs { get; } = new();
    public Dictionary<string, EnemyRuntimeState> Enemies { get; } = new(StringComparer.Ordinal);
    public List<EnemyRuntimeState> PendingEnemyRespawns { get; } = new();
    public Dictionary<string, LootRuntimeState> Loot { get; } = new(StringComparer.Ordinal);
    public HashSet<(int ChunkX, int ChunkY)> EnemyChunksInitialized { get; } = new();
    public Dictionary<string, string> SeatOccupants { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SeatByPlayer { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, SpatialHashGrid> Grids { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, PlayerSnapshotMarker>> SpaceMarkers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, PlayerState>> SpaceProtos { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<PlayerRuntimeState>> SpaceGroups { get; } = new(StringComparer.Ordinal);

    private PlayerRuntimeState[] _membersSnapshot = Array.Empty<PlayerRuntimeState>();
    private PlayerSpatialSnapshot[] _spatialSnapshot = Array.Empty<PlayerSpatialSnapshot>();
    private int _membershipDirty = 1;

    public PlayerRuntimeState[] MembersSnapshot => Volatile.Read(ref _membersSnapshot);
    public PlayerSpatialSnapshot[] SpatialSnapshot => Volatile.Read(ref _spatialSnapshot);

    public void MarkMembershipDirty() => Interlocked.Exchange(ref _membershipDirty, 1);

    public PlayerRuntimeState[] RefreshMembersIfDirty()
    {
        if (Interlocked.Exchange(ref _membershipDirty, 0) != 0)
        {
            PlayerRuntimeState[] members;
            using (LockOrderGuard.EnterInstance(Gate))
            {
                members = Members.Values.ToArray();
            }

            Volatile.Write(ref _membersSnapshot, members);
        }

        return _membersSnapshot;
    }

    public PlayerSpatialSnapshot[] PublishSpatialSnapshot(PlayerRuntimeState[] members)
    {
        var spatial = new PlayerSpatialSnapshot[members.Length];
        for (var i = 0; i < members.Length; i++)
        {
            var p = members[i];
            Vector2 pos;
            string interior;
            bool joined;
            using (LockOrderGuard.EnterPlayer(p.Gate))
            {
                pos = p.Position;
                interior = p.InteriorId;
                joined = p.JoinedWorld;
            }

            spatial[i] = joined
                ? new PlayerSpatialSnapshot(p, p.PlayerId, interior, pos)
                : new PlayerSpatialSnapshot(p, string.Empty, string.Empty, new Vector2(float.NaN, float.NaN));
        }

        Volatile.Write(ref _spatialSnapshot, spatial);
        return spatial;
    }
}
