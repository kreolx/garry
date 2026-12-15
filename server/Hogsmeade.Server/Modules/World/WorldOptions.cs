using Hogsmeade.Contracts;

namespace Hogsmeade.Server.Modules.World;

public sealed class WorldOptions
{
    public const string SectionName = "World";

    public int InstancePlayerLimit { get; set; } = ProtocolConstants.DefaultInstancePlayerLimit;
    public long WorldSeed { get; set; } = 20261214;
    public uint GeneratorVersion { get; set; } = 1;
    public string NodeId { get; set; } = string.Empty;
    public string PublicEndpointUrl { get; set; } = "ws://localhost:8080/ws";
    public int MaxInstancesPerDistrict { get; set; } = 1024;
    public int TransferTokenTtlSeconds { get; set; } = 30;
    public int InstanceOwnershipTtlSeconds { get; set; } = 30;
    public string RedisKeyPrefix { get; set; } = "hogsmeade:world";
    public bool EnableRedisCatalog { get; set; }
}
