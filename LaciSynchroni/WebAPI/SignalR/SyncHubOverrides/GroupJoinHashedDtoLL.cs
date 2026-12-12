using LaciSynchroni.Common.Data;
using LaciSynchroni.Common.Data.Enum;
using MessagePack;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

// Lightless wire format (LightlessAPI Dto/Group/GroupJoinHashedDto.cs)
[MessagePackObject(keyAsPropertyName: true)]
public sealed record GroupJoinHashedDtoLL(GroupData Group, string HashedPassword, GroupUserPreferredPermissions GroupUserPreferredPermissions);
