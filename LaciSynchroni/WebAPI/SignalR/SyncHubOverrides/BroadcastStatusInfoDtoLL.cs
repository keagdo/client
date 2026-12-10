using MessagePack;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

// Lightless wire format (LightlessAPI Dto/User/BroadcastStatusInfoDto.cs)
[MessagePackObject(keyAsPropertyName: true)]
public sealed class BroadcastStatusInfoDtoLL
{
    public required string HashedCID { get; init; }
    public required bool IsBroadcasting { get; init; }
    public TimeSpan? TTL { get; init; }
    public string? GID { get; init; }
}
