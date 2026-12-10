using LaciSynchroni.Common.Data;
using MessagePack;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// PlayerSync wire format for a syncshell broadcast received by the player (MareSynchronosAPI Dto/Group/GroupBroadcastDto.cs).
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record GroupBroadcastDtoPS(GroupData Group, UserData Owner, List<UserData> Broadcasters, ulong CurrentMemberCount, bool Passwordless, bool IsGuestModeEnabled);
