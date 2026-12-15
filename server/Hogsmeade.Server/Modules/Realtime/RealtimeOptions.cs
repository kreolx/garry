using Hogsmeade.Contracts;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class RealtimeOptions
{
    public const string SectionName = "Realtime";

    public int MaxEnvelopeBytes { get; set; } = 16 * 1024;
    public int ChunkMaxEnvelopeBytes { get; set; } = 256 * 1024;
    public float MoveSpeedPxPerSecond { get; set; } = ProtocolConstants.PlayerSpeedPxPerSecond;
    public float PlayerRadiusPx { get; set; } = 10f;
    public float AoiCellSizePx { get; set; } = 256f;
    public float AoiRadiusPx { get; set; } = 768f;
    public int InputRateLimitHz { get; set; } = ProtocolConstants.ClientInputRateHz;
    public int InputRateLimitBurst { get; set; } = 6;
    public int InputHoldMs { get; set; } = 120;
    public int ConnectionMessagesPerSecond { get; set; } = 90;
    public int ConnectionMessagesBurst { get; set; } = 180;
    public int AccountMessagesPerSecond { get; set; } = 120;
    public int IpMessagesPerSecond { get; set; } = 600;
    public int IpConnectionsPerMinute { get; set; } = 60;
    public int MaxOutboundQueueMessages { get; set; } = 256;
    public int HelloTimeoutSeconds { get; set; } = 10;
    public int HeartbeatIntervalSeconds { get; set; } = 10;
    public int HeartbeatTimeoutSeconds { get; set; } = 30;
    public int ReconnectGraceSeconds { get; set; } = 30;
    public int HandoffTimeoutSeconds { get; set; } = 10;
    public int HandoffRetryCooldownMs { get; set; } = 1000;
    public float SnowballSpeedPxPerSecond { get; set; } = 340f;
    public float SnowballLifetimeSeconds { get; set; } = 2.0f;
    public float SnowballRadiusPx { get; set; } = 6f;
    public int SnowballCooldownMs { get; set; } = 500;
    public float SnowballMaxTargetDistancePx { get; set; } = 512f;
    public int MaxSnowballsPerInstance { get; set; } = 64;
    public float SnowClearHoldSeconds { get; set; } = 0.5f;
    public float SnowClearRangePx { get; set; } = 96f;
    public long SnowClearRewardTickets { get; set; } = 1;
    public double SnowClearRewardCooldownSeconds { get; set; } = 5.0;
    public int SnowRestoreSeconds { get; set; } = 300;
    public float DoorRangePx { get; set; } = 64f;
    public float InteractionRangePx { get; set; } = 80f;
    public int CheckpointIntervalSeconds { get; set; } = 15;
    public int PersistenceFlushIntervalSeconds { get; set; } = 2;
    public bool SimulationEnabled { get; set; } = true;
    public int MaxInboundCommandQueue { get; set; } = 64;
    public int MaxParallelInstances { get; set; } = 8;
    public int WorldStateSyncIntervalMs { get; set; } = 500;
    public int MiniGameKeyframeIntervalTicks { get; set; } = 100;
    public int SlowConsumerQueueThreshold { get; set; } = 24;
    public double SnapshotAckGraceSeconds { get; set; } = 2.0;
    public int SimulationStallThresholdMs { get; set; } = 2000;
    public int ColliderCellSizePx { get; set; } = 128;
    public int ChunkCacheCapacity { get; set; } = 512;
    public int InteriorColliderCacheCapacity { get; set; } = 1024;
    public int PlayerSnowChunkTrackingCapacity { get; set; } = 256;
    public int MaxRecentSnowRestoresPerChunk { get; set; } = 32;
}

public sealed class ObservabilityOptions
{
    public const string SectionName = "Observability";

    public bool Enabled { get; set; } = true;
    public bool PrometheusEnabled { get; set; } = true;
    public string PrometheusPath { get; set; } = "/metrics";
    public bool AspNetCoreInstrumentationEnabled { get; set; } = true;
    public bool HttpInstrumentationEnabled { get; set; } = false;
    public bool RuntimeInstrumentationEnabled { get; set; } = true;
}
