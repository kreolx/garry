using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public static class WorldProtocolMapping
{
    public static InstanceAssigned ToInstanceAssigned(this WorldAssignment assignment, string? transferToken = null) =>
        new()
        {
            DistrictId = assignment.District.Id,
            InstanceId = assignment.InstanceId,
            DistrictOriginChunkX = assignment.DistrictOriginChunkX,
            DistrictOriginChunkY = assignment.DistrictOriginChunkY,
            EndpointUrl = assignment.EndpointUrl,
            TransferToken = transferToken ?? string.Empty,
            FencingSessionId = assignment.FencingSessionId,
            WorldSeed = assignment.WorldSeed,
            GeneratorVersion = assignment.GeneratorVersion,
        };

    public static TransferBegin ToTransferBegin(this HandoffTicket ticket) =>
        new()
        {
            TransferId = ticket.TransferId,
            DistrictId = ticket.TargetDistrict.Id,
            InstanceId = ticket.TargetInstanceId,
            EndpointUrl = ticket.EndpointUrl,
            TransferToken = ticket.TransferToken,
            FencingSessionId = ticket.FencingSessionId,
        };

    public static Error ToProtocolError(this WorldError error, string? requestId = null) =>
        new()
        {
            Code = error.Code,
            Message = error.Message,
            Fatal = error.Code is ErrorCode.StaleFencingSession or ErrorCode.Unauthenticated,
            RequestId = requestId ?? string.Empty,
        };
}
