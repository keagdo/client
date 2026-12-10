using MessagePack;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

// Lightless wire format (LightlessAPI Dto/User/BroadcastStatusBatchDto.cs)
[MessagePackObject(keyAsPropertyName: true)]
public sealed class BroadcastStatusBatchDtoLL
{
    public Dictionary<string, BroadcastStatusInfoDtoLL> Results { get; init; } = new(StringComparer.Ordinal);
}
