using LaciSynchroni.Common.Dto.CharaData;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using System.Numerics;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// Receiving PlayerSync syncshell broadcasts, like PlayerSync's BroadcastManager without the sending part:
/// start listening once per connection, then poll the broadcasts for the player's location every few seconds.
/// </summary>
internal partial class SyncHubClientPS
{
    private static readonly TimeSpan BroadcastPollInterval = TimeSpan.FromSeconds(5); // as PlayerSync's client

    private IReadOnlyList<BroadcastSyncshell> _broadcastSyncshells = [];
    private DateTime _nextBroadcastPoll = DateTime.MinValue;
    private int _broadcastPollRunning;
    private uint _broadcastTerritory;
    // The connection that listening was started on; a new connection (or the server ending it) needs a new start
    private string? _broadcastListeningConnectionId;
    private HubConnection? _broadcastHandlerConnection;

    public override bool SupportsSyncshellBroadcasts => true;
    public override IReadOnlyList<BroadcastSyncshell> BroadcastSyncshells => _broadcastSyncshells;

    // Called on the framework thread
    protected override void OnDelayedFrameworkUpdate()
    {
        var wanted = IsConnected && ServerToUse.ReceiveSyncshellBroadcasts && DalamudUtil.IsLoggedIn;
        if (!wanted)
        {
            _broadcastSyncshells = [];
            if (_broadcastListeningConnectionId != null && Interlocked.CompareExchange(ref _broadcastPollRunning, 1, 0) == 0)
            {
                _broadcastListeningConnectionId = null;
                _ = Task.Run(StopBroadcastListening);
            }
            return;
        }

        // zoned: the old zone's syncshells are gone, so drop them and look again right away (both reference clients clear on zone switch)
        var territory = DalamudUtil.GetMapData().TerritoryId;
        if (territory != _broadcastTerritory)
        {
            _broadcastTerritory = territory;
            _broadcastSyncshells = [];
            _nextBroadcastPoll = DateTime.MinValue;
        }
        if (DateTime.UtcNow < _nextBroadcastPoll || DalamudUtil.GetPlayerPtr() == IntPtr.Zero
            || Interlocked.CompareExchange(ref _broadcastPollRunning, 1, 0) != 0) return;
        _nextBroadcastPoll = DateTime.UtcNow + BroadcastPollInterval;

        var location = GetBroadcastLocation();
        _ = Task.Run(async () =>
        {
            try
            {
                await EnsureBroadcastListening().ConfigureAwait(false);
                var broadcasts = await _connection!.InvokeAsync<List<GroupBroadcastDtoPS>>("BroadcastReceive", location).ConfigureAwait(false);
                Logger.LogTrace("[PS] {count} syncshell broadcasts received", broadcasts.Count);
                if (_broadcastTerritory != territory) return; // you zoned meanwhile
                _broadcastSyncshells = broadcasts.DistinctBy(b => b.Group.GID, StringComparer.Ordinal)
                    // No join password from PlayerSync: the join dialog asks for it (empty for passwordless syncshells)
                    .Select(b => new BroadcastSyncshell(b.Group, b.Owner.AliasOrUID, b.CurrentMemberCount, null,
                        b.Broadcasters.Select(u => u.AliasOrUID).ToList()))
                    .ToList();
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "[PS] Broadcast poll failed");
            }
            finally
            {
                _broadcastPollRunning = 0;
            }
        });
    }

    private async Task EnsureBroadcastListening()
    {
        var connection = _connection!;
        if (!ReferenceEquals(_broadcastHandlerConnection, connection))
        {
            // The server confirms start and stop, and may end listening on its own
            connection.On<bool>("Client_BroadcastListeningChanged", isListening =>
            {
                Logger.LogDebug("[PS] Broadcast listening is now {state}", isListening);
                if (!isListening) _broadcastListeningConnectionId = null;
            });
            _broadcastHandlerConnection = connection;
        }

        if (_broadcastListeningConnectionId != null && string.Equals(_broadcastListeningConnectionId, connection.ConnectionId, StringComparison.Ordinal)) return;

        var ownHashedCid = await DalamudUtil.GetPlayerNameHashedAsync().ConfigureAwait(false);
        await connection.InvokeAsync("BroadcastStartListening", ownHashedCid).ConfigureAwait(false);
        _broadcastListeningConnectionId = connection.ConnectionId;
    }

    private async Task StopBroadcastListening()
    {
        try
        {
            if (IsConnected) await _connection!.InvokeAsync("BroadcastStopListening").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[PS] Stopping broadcast listening failed");
        }
        finally
        {
            _broadcastPollRunning = 0;
        }
    }

    private WorldData GetBroadcastLocation()
    {
        var player = DalamudUtil.GetPlayerCharacter();
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, player.Rotation);
        return new WorldData
        {
            LocationInfo = DalamudUtil.GetMapData(),
            PositionX = player.Position.X,
            PositionY = player.Position.Y,
            PositionZ = player.Position.Z,
            RotationX = rotation.X,
            RotationY = rotation.Y,
            RotationZ = rotation.Z,
            RotationW = rotation.W,
            ScaleX = 1f,
            ScaleY = 1f,
            ScaleZ = 1f,
        };
    }
}
