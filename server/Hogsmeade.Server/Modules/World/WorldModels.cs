using System.Numerics;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public enum WorldInstanceStatus
{
    Active = 0,
    Sleeping = 1,
}

public sealed record WorldInstanceSnapshot(
    string InstanceId,
    DistrictKey District,
    int Index,
    WorldInstanceStatus Status,
    int PlayerCount,
    int ReservedCount,
    int PlayerLimit,
    string OwnerNodeId,
    string EndpointUrl)
{
    public int AvailableSlots => PlayerLimit <= 0
        ? int.MaxValue
        : Math.Max(0, PlayerLimit - PlayerCount - ReservedCount);
    public bool IsFull => AvailableSlots <= 0;
}

public sealed record PlayerWorldState(
    string PlayerId,
    DistrictKey District,
    string InstanceId,
    Vector2 Position,
    string? InteriorId,
    ulong FencingSessionId,
    bool IsInTransit,
    DistrictKey LastSafeDistrict,
    string LastSafeInstanceId,
    Vector2 LastSafePosition,
    string? LastSafeInteriorId);

public sealed record WorldAssignment(
    string PlayerId,
    DistrictKey District,
    string InstanceId,
    int DistrictOriginChunkX,
    int DistrictOriginChunkY,
    string EndpointUrl,
    ulong FencingSessionId,
    long WorldSeed,
    uint GeneratorVersion,
    Vector2 SpawnPoint);

public sealed record HandoffTicket(
    string TransferId,
    string PlayerId,
    DistrictKey SourceDistrict,
    string SourceInstanceId,
    DistrictKey TargetDistrict,
    string TargetInstanceId,
    int DistrictOriginChunkX,
    int DistrictOriginChunkY,
    string EndpointUrl,
    string TransferToken,
    ulong FencingSessionId,
    long WorldSeed,
    uint GeneratorVersion,
    Vector2 SpawnPoint,
    DateTimeOffset ExpiresAtUtc);

public readonly record struct WorldError(ErrorCode Code, string Message)
{
    public static readonly WorldError None = new(ErrorCode.Unspecified, string.Empty);
    public bool IsSuccess => Code == ErrorCode.Unspecified;

    public static WorldError From(ErrorCode code, string message) => new(code, message);
}

public readonly record struct WorldResult<T>(T? Value, WorldError Error)
{
    public bool Success => Error.IsSuccess;

    public static WorldResult<T> Ok(T value) => new(value, WorldError.None);

    public static WorldResult<T> Fail(ErrorCode code, string message) => new(default, new WorldError(code, message));

    public static WorldResult<T> Fail(WorldError error) => new(default, error);
}
