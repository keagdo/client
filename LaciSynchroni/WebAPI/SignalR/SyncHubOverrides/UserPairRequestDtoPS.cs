using LaciSynchroni.Common.Data;
using MessagePack;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

// PlayerSync's pair request DTO. Name and shape must match PlayerSync's API (MareSynchronos.API.Dto.User.UserPairRequestDto).
// Its own file, identical in feat/ps-pair-requests and feat/right-click-pair, so either branch builds alone and both merge cleanly.
[MessagePackObject(keyAsPropertyName: true)]
public record UserPairRequestDtoPS(string? RequestTargetIdent = null, UserData? UserData = null);
