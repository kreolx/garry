namespace Hogsmeade.Contracts;

public static class ProtocolConstants
{
    public const uint CurrentProtocolVersion = 1;
    public const int MaxEnvelopeBytes = 64 * 1024;
    public const int SimulationTickRateHz = 20;
    public const int SnapshotRateHz = 10;
    public const int ClientInputRateHz = 30;
    public const int ChunkSizeTiles = 128;
    public const int TileSizePixels = 32;
    public const int DistrictSizeChunks = 4;
    public const int DefaultInstancePlayerLimit = 50;
    public const float PlayerSpeedPxPerSecond = 170f;
}
