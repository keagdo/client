using LaciSynchroni.Common.Data;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.Common.Dto.Group;
using LaciSynchroni.Utils;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// Receiving Lightless syncshell broadcasts (part of Lightfinder), without Lightfinder itself: asks the server which
/// players around are broadcasting a syncshell, then for those syncshells. Same calls, batching and caching as Lightless'
/// own client (LightFinderDiscoveryState / LightFinderScannerService / LightFinderSyncshellService): each player is
/// looked up once and then only when their cached answer expires, and syncshells only when the set of broadcasts changes.
/// </summary>
internal partial class SyncHubClientLL
{
    // Lightless' server reads at most this many CIDs per lookup (BroadcastConfiguration.DefaultMaxStatusBatchSize)
    private const int BroadcastLookupBatchSize = 30;
    // Cache lifetimes as in LightFinderDiscoveryState
    private static readonly TimeSpan BroadcastNegativeTtl = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BroadcastMaxTtl = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan BroadcastRetryDelay = TimeSpan.FromSeconds(5);

    // Per hashed CID: until when the answer holds, and the syncshell broadcast (null: none)
    private readonly Dictionary<string, (DateTime Expiry, string? Gid)> _broadcastCache = new(StringComparer.Ordinal);
    private readonly Lock _broadcastLock = new();
    private IReadOnlyList<BroadcastSyncshell> _broadcastSyncshells = [];
    private string? _broadcastGroupsKey; // the (CID, GID) set the syncshell list was fetched for
    private int _broadcastGeneration; // bumped when the cache is dropped, so an in-flight lookup doesn't refill it
    private DateTime _broadcastRetryAfter = DateTime.MinValue;
    private int _broadcastPollRunning;
    private uint _broadcastTerritory;

    public override bool SupportsSyncshellBroadcasts => true;
    public override IReadOnlyList<BroadcastSyncshell> BroadcastSyncshells => _broadcastSyncshells;

    public override async Task<GroupJoinInfoDto> GroupJoinBroadcast(GroupData group, string joinPassword)
    {
        // The broadcast gave the hashed password; GroupJoin would hash it again (LightlessHub.GroupJoin.cs)
        return await _connection!.InvokeAsync<GroupJoinInfoDto>("GroupJoinHashed",
            new GroupJoinHashedDtoLL(group, joinPassword, GroupUserPreferredPermissions.NoneSet)).ConfigureAwait(false);
    }

    // Called on the framework thread, about once a second
    protected override void OnDelayedFrameworkUpdate()
    {
        if (!IsConnected || !ServerToUse.ReceiveSyncshellBroadcasts || !DalamudUtil.IsLoggedIn)
        {
            ResetBroadcasts();
            return;
        }

        // zoned: the old zone's syncshells are gone, so drop them and look again right away (both reference clients clear on zone switch)
        var territory = DalamudUtil.GetMapData().TerritoryId;
        if (territory != _broadcastTerritory)
        {
            _broadcastTerritory = territory;
            ResetBroadcasts();
        }
        if (DateTime.UtcNow < _broadcastRetryAfter || Volatile.Read(ref _broadcastPollRunning) != 0) return;

        var playersAround = DalamudUtil.GetVisiblePlayerNamesByHashedCid();
        playersAround.Remove(DalamudUtil.GetCID().ToString().GetHash256()); // not yourself, as Lightless
        List<string> toLookUp;
        string groupsKey;
        lock (_broadcastLock)
        {
            var now = DateTime.UtcNow;
            foreach (var cid in _broadcastCache.Keys.ToList())
            {
                if (!playersAround.ContainsKey(cid) || _broadcastCache[cid].Expiry <= now) _broadcastCache.Remove(cid);
            }
            toLookUp = playersAround.Keys.Where(cid => !_broadcastCache.ContainsKey(cid)).Take(BroadcastLookupBatchSize).ToList();
            groupsKey = GroupsKey();
        }
        if (toLookUp.Count == 0 && string.Equals(groupsKey, _broadcastGroupsKey, StringComparison.Ordinal)) return;

        Interlocked.Exchange(ref _broadcastPollRunning, 1);
        var generation = _broadcastGeneration;
        _ = Task.Run(async () =>
        {
            try
            {
                await UpdateBroadcasts(toLookUp, playersAround, generation).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _broadcastRetryAfter = DateTime.UtcNow + BroadcastRetryDelay;
                Logger.LogDebug(ex, "[LL] Broadcast syncshell lookup failed");
            }
            finally
            {
                Volatile.Write(ref _broadcastPollRunning, 0);
            }
        });
    }

    private void ResetBroadcasts()
    {
        lock (_broadcastLock)
        {
            _broadcastGeneration++;
            _broadcastCache.Clear();
            _broadcastSyncshells = [];
            _broadcastGroupsKey = null;
        }
    }

    // Call under _broadcastLock
    private string GroupsKey() => string.Join(';', _broadcastCache.Where(e => e.Value.Gid != null)
        .Select(e => e.Key + ':' + e.Value.Gid).Order(StringComparer.Ordinal));

    private async Task UpdateBroadcasts(List<string> toLookUp, Dictionary<string, string> playersAround, int generation)
    {
        if (toLookUp.Count > 0)
        {
            // Null when the server has broadcasts turned off
            var result = await _connection!.InvokeAsync<BroadcastStatusBatchDtoLL?>("AreUsersBroadcasting", toLookUp).ConfigureAwait(false);
            lock (_broadcastLock)
            {
                if (generation != _broadcastGeneration) return;
                var now = DateTime.UtcNow;
                foreach (var cid in toLookUp)
                {
                    BroadcastStatusInfoDtoLL? info = null;
                    result?.Results.TryGetValue(cid, out info);
                    // TTLs as LightFinderDiscoveryState.QueryAsync
                    var ttl = info switch
                    {
                        null when result != null => BroadcastRetryDelay,
                        { IsBroadcasting: true, TTL: { } duration } => TimeSpan.FromTicks(Math.Clamp(duration.Ticks, 0, BroadcastMaxTtl.Ticks)),
                        _ => BroadcastNegativeTtl,
                    };
                    _broadcastCache[cid] = (now + ttl, info?.IsBroadcasting == true && !string.IsNullOrEmpty(info.GID) ? info.GID : null);
                }
            }
        }

        List<BroadcastStatusInfoDtoLL> broadcasts;
        string groupsKey;
        lock (_broadcastLock)
        {
            if (generation != _broadcastGeneration) return;
            groupsKey = GroupsKey();
            if (string.Equals(groupsKey, _broadcastGroupsKey, StringComparison.Ordinal)) return;
            var now = DateTime.UtcNow;
            broadcasts = _broadcastCache.Where(e => e.Value.Gid != null)
                .Select(e => new BroadcastStatusInfoDtoLL { HashedCID = e.Key, IsBroadcasting = true, TTL = e.Value.Expiry - now, GID = e.Value.Gid })
                .ToList();
        }

        var groups = broadcasts.Count == 0 ? []
            : await _connection!.InvokeAsync<List<GroupJoinDto>>("GetBroadcastedGroups", broadcasts).ConfigureAwait(false);
        Logger.LogTrace("[LL] {broadcasts} syncshell broadcasts around, {groups} syncshells", broadcasts.Count, groups.Count);
        // The server sends the syncshell's hashed password, which GroupJoinHashed/GroupJoinFinalize accept as is (as Lightless' client joins)
        var found = groups.DistinctBy(g => g.Group.GID, StringComparer.Ordinal)
            .Select(g => new BroadcastSyncshell(g.Group, null, null, g.Password,
                // We asked by the hashed CIDs of the players around, so each broadcast maps back to a character name
                broadcasts.Where(b => string.Equals(b.GID, g.Group.GID, StringComparison.OrdinalIgnoreCase))
                    .Select(b => playersAround.GetValueOrDefault(b.HashedCID, "?")).ToList()))
            .ToList();
        lock (_broadcastLock)
        {
            if (generation != _broadcastGeneration) return; // zoned, disconnected or turned off meanwhile
            _broadcastSyncshells = found;
            _broadcastGroupsKey = groupsKey;
        }
    }
}
