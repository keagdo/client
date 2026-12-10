using LaciSynchroni.Common.Dto.Group;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// Receiving Lightless syncshell broadcasts (part of Lightfinder), without Lightfinder itself: asks the server which
/// players around are broadcasting a syncshell, then for those syncshells. Same calls as Lightless' own client
/// (LightFinderScannerService / LightFinderSyncshellService).
/// </summary>
internal partial class SyncHubClientLL
{
    private static readonly TimeSpan BroadcastPollInterval = TimeSpan.FromSeconds(10);
    // Lightless' server reads at most this many CIDs per lookup (BroadcastConfiguration.DefaultMaxStatusBatchSize)
    private const int BroadcastLookupBatchSize = 30;

    private IReadOnlyList<BroadcastSyncshell> _broadcastSyncshells = [];
    private DateTime _nextBroadcastPoll = DateTime.MinValue;
    private int _broadcastPollRunning;

    public override bool SupportsSyncshellBroadcasts => true;
    public override IReadOnlyList<BroadcastSyncshell> BroadcastSyncshells => _broadcastSyncshells;

    // Called on the framework thread
    protected override void OnDelayedFrameworkUpdate()
    {
        if (!IsConnected || !ServerToUse.ReceiveSyncshellBroadcasts || !DalamudUtil.IsLoggedIn)
        {
            _broadcastSyncshells = [];
            return;
        }
        if (DateTime.UtcNow < _nextBroadcastPoll || Interlocked.CompareExchange(ref _broadcastPollRunning, 1, 0) != 0) return;
        _nextBroadcastPoll = DateTime.UtcNow + BroadcastPollInterval;

        var playersAround = DalamudUtil.GetVisiblePlayerNamesByHashedCid();
        _ = Task.Run(async () =>
        {
            try
            {
                _broadcastSyncshells = await FetchBroadcastSyncshells(playersAround).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "[LL] Broadcast syncshell lookup failed");
            }
            finally
            {
                _broadcastPollRunning = 0;
            }
        });
    }

    private async Task<IReadOnlyList<BroadcastSyncshell>> FetchBroadcastSyncshells(Dictionary<string, string> playersAround)
    {
        var broadcasts = new List<BroadcastStatusInfoDtoLL>();
        foreach (var batch in playersAround.Keys.Chunk(BroadcastLookupBatchSize))
        {
            // Null when the server has broadcasts turned off
            var result = await _connection!.InvokeAsync<BroadcastStatusBatchDtoLL?>("AreUsersBroadcasting", batch.ToList()).ConfigureAwait(false);
            if (result == null) return [];
            broadcasts.AddRange(result.Results.Values.Where(b => b.IsBroadcasting && !string.IsNullOrEmpty(b.GID)));
        }
        if (broadcasts.Count == 0) return [];

        var groups = await _connection!.InvokeAsync<List<GroupJoinDto>>("GetBroadcastedGroups", broadcasts).ConfigureAwait(false);
        Logger.LogTrace("[LL] {broadcasts} syncshell broadcasts around, {groups} syncshells", broadcasts.Count, groups.Count);
        // The server sends the syncshell's hashed password, which GroupJoinFinalize accepts as is (as Lightless' client joins)
        return groups.DistinctBy(g => g.Group.GID, StringComparer.Ordinal)
            .Select(g => new BroadcastSyncshell(g.Group, null, null, g.Password,
                // We asked by the hashed CIDs of the players around, so each broadcast maps back to a character name
                broadcasts.Where(b => string.Equals(b.GID, g.Group.GID, StringComparison.OrdinalIgnoreCase))
                    .Select(b => playersAround.GetValueOrDefault(b.HashedCID, "?")).ToList()))
            .ToList();
    }
}
