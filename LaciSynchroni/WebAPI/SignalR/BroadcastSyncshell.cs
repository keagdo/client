using LaciSynchroni.Common.Data;

namespace LaciSynchroni.WebAPI;

/// <summary>
/// A syncshell that a player nearby broadcasts, as a service reports it. Service clients that support
/// broadcasts translate their own wire format into this.
/// </summary>
/// <param name="Group">The syncshell.</param>
/// <param name="OwnerAliasOrUid">Its owner, when the service tells.</param>
/// <param name="MemberCount">Its member count, when the service tells.</param>
/// <param name="JoinPassword">When set, the syncshell can be joined directly by finalizing the join with this password.
/// When null, the user enters the password in the join dialog.</param>
/// <param name="BroadcastBy">Who broadcasts it: character names, or the service's user aliases/UIDs when that's all it tells.</param>
public sealed record BroadcastSyncshell(GroupData Group, string? OwnerAliasOrUid, ulong? MemberCount, string? JoinPassword, IReadOnlyList<string> BroadcastBy);
