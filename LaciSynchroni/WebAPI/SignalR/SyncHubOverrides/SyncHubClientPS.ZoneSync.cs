using FFXIVClientStructs.FFXIV.Client.Game;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.Common.Data.Extensions;
using LaciSynchroni.Common.Dto.CharaData;
using LaciSynchroni.Common.Dto.Group;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// PlayerSync's Zone Sync: while it's on for this server, joins PlayerSync's syncshell for the current location
/// after every zone change, like PlayerSync's GroupZoneSyncManager. The server picks the syncshell; it arrives
/// like any other syncshell join. The location is only sent when every check passes; otherwise this leaves the
/// zone syncshells it's in.
/// </summary>
internal partial class SyncHubClientPS
{
    // PlayerSync's ZoneJoinDelayTime and its slider range; also keeps fast teleports from sending every zone on the way
    internal const int MinJoinDelaySeconds = 5;
    internal const int MaxJoinDelaySeconds = 30;
    private TimeSpan ZoneSyncDelay => TimeSpan.FromSeconds(Math.Clamp(_zoneSyncConfig.Current.JoinDelaySeconds, MinJoinDelaySeconds, MaxJoinDelaySeconds));
    // PlayerSync's Constants.GroupZoneSyncPrefix: zone syncshell GIDs start with it
    internal const string ZoneGroupPrefix = "ZONE";

    private readonly ZoneSyncConfigServicePS _zoneSyncConfig;
    private readonly DalamudUtilService _zoneSyncDalamudUtil;
    private readonly PairManager _zoneSyncPairManager;
    private readonly ServerConfigurationManager _zoneSyncServerConfig;
    private readonly Lock _zoneSyncLock = new();
    private CancellationTokenSource? _zoneSyncCts;

    private bool ZoneSyncEnabled => _zoneSyncConfig.IsEnabled(_zoneSyncServerConfig.GetServerByIndex(ServerIndex).ServerUri);

    private void SubscribeToZoneSync()
    {
        Mediator.Subscribe<ZoneSwitchEndMessage>(this, _ => ScheduleZoneSync());
        Mediator.Subscribe<ConnectedMessage>(this, msg =>
        {
            if (msg.serverIndex != ServerIndex || !ZoneSyncEnabled) return;
            _ = _zoneSyncConfig.RefreshZoneListIfStaleAsync();
            ScheduleZoneSync();
        });
        Mediator.Subscribe<ZoneSyncRulesChangedMessagePS>(this, _ => ScheduleZoneSync());
        Mediator.Subscribe<ZoneSyncToggledMessagePS>(this, msg =>
        {
            if (msg.ServerIndex != ServerIndex) return;
            if (msg.Enabled)
            {
                _ = _zoneSyncConfig.RefreshZoneListIfStaleAsync();
                ScheduleZoneSync();
            }
            else
            {
                CancelZoneSync();
                _ = LeaveZoneGroupsAsync("Zone Sync turned off");
            }
        });
    }

    /// <summary>Restarts the delay on every call, so only the last zone change sends.</summary>
    private void ScheduleZoneSync()
    {
        if (!ZoneSyncEnabled) return;

        var cts = new CancellationTokenSource();
        CancellationTokenSource? old;
        lock (_zoneSyncLock)
        {
            old = _zoneSyncCts;
            _zoneSyncCts = cts;
        }
        old?.Cancel();
        old?.Dispose();

        Logger.LogDebug("[PS] Zone Sync: scheduled in {delay}s", ZoneSyncDelay.TotalSeconds);
        _ = ZoneSyncAfterDelayAsync(cts.Token);
    }

    private void CancelZoneSync()
    {
        CancellationTokenSource? old;
        lock (_zoneSyncLock)
        {
            old = _zoneSyncCts;
            _zoneSyncCts = null;
        }
        old?.Cancel();
        old?.Dispose();
    }

    private async Task ZoneSyncAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(ZoneSyncDelay, token).ConfigureAwait(false);
            await SendZoneJoinAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // a newer zone change or the toggle took over
            Logger.LogDebug("[PS] Zone Sync: scheduled join cancelled");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[PS] Zone Sync failed");
        }
    }

    private async Task SendZoneJoinAsync(CancellationToken token)
    {
        if (!IsConnected || !ZoneSyncEnabled)
        {
            Logger.LogDebug("[PS] Zone Sync: skipped (connected {connected}, enabled {enabled})", IsConnected, ZoneSyncEnabled);
            return;
        }

        Logger.LogDebug("[PS] Zone Sync: reading location");
        var (location, instance, inDuty, inPvP, isZoning, dataCenter) = await _zoneSyncDalamudUtil.RunOnFrameworkThread(() =>
            (_zoneSyncDalamudUtil.GetMapData(), GetInstanceNumber(), _zoneSyncDalamudUtil.IsBoundByDuty,
             _zoneSyncDalamudUtil.IsPvPExcludingDen, _zoneSyncDalamudUtil.IsZoning,
             _zoneSyncDalamudUtil.GetPlayerCharacter()?.CurrentWorld.ValueNullable?.DataCenter.RowId ?? 0)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if (isZoning) // another zone change is under way and will schedule its own join
        {
            Logger.LogDebug("[PS] Zone Sync: skipped, still zoning (territory {territory})", location.TerritoryId);
            return;
        }

        // Each check below means: not sure the location is right and allowed, so send nothing
        string? skipReason = null;
        if (location.ServerId == 0 || location.TerritoryId == 0) skipReason = "location unknown";
        else if ((inDuty || inPvP) && dataCenter == 0) skipReason = "data center unknown";
        else if (!_zoneSyncConfig.IsZoneAllowed(location.TerritoryId)) skipReason = $"zone {location.TerritoryId} not allowed by PlayerSync's zone list";
        else if (_zoneSyncConfig.IsZoneDenied(location.TerritoryId)) skipReason = $"zone {location.TerritoryId} is denied";

        var defaultPermissions = ConnectionDto?.DefaultPreferredPermissions;
        if (skipReason == null && defaultPermissions == null) skipReason = "default permissions unknown";

        if (skipReason != null)
        {
            await LeaveZoneGroupsAsync(skipReason).ConfigureAwait(false);
            return;
        }

        // Like PlayerSync's GroupZoneSyncManager: an instance gets its own syncshell, and a duty or PvP match is
        // shared across the data center (players from any world on it), so the data center id goes in place of the world
        if (instance > 0 || inDuty || inPvP) location.RoomId = instance;
        if (inDuty || inPvP) location.ServerId = dataCenter;

        var permissions = GroupUserPreferredPermissions.NoneSet;
        permissions.SetDisableSounds(defaultPermissions!.DisableGroupSounds);
        permissions.SetDisableAnimations(defaultPermissions.DisableGroupAnimations);
        permissions.SetDisableVFX(defaultPermissions.DisableGroupVFX);

        Logger.LogDebug("[PS] Zone Sync: joining for world {world}, territory {territory}, ward {ward}, house {house}, room {room}",
            location.ServerId, location.TerritoryId, location.WardId, location.HouseId, location.RoomId);
        var joined = await _connection!.InvokeAsync<bool>("GroupZoneJoin", new GroupZoneJoinDtoPS(location, permissions), token).ConfigureAwait(false);
        Logger.LogDebug("[PS] Zone Sync: server answered {joined}", joined);
        if (joined) Mediator.Publish(new ZoneSyncJoinedMessagePS(ServerIndex, location, inDuty || inPvP));
    }

    private async Task LeaveZoneGroupsAsync(string reason)
    {
        if (!IsConnected) return;

        var zoneGroups = _zoneSyncPairManager.Groups.Keys
            .Where(k => k.ServerIndex == ServerIndex && k.GroupData.GID.StartsWith(ZoneGroupPrefix, StringComparison.Ordinal))
            .ToList();
        if (zoneGroups.Count == 0)
        {
            Logger.LogDebug("[PS] Zone Sync: not joining ({reason})", reason);
            return;
        }

        foreach (var group in zoneGroups)
        {
            try
            {
                Logger.LogDebug("[PS] Zone Sync: leaving {gid} ({reason})", group.GroupData.GID, reason);
                await GroupLeave(new GroupDto(group.GroupData)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "[PS] Zone Sync: couldn't leave {gid}", group.GroupData.GID);
            }
        }
    }

    /// <summary>The open-world instance number (0 outside instanced areas). Framework thread only.</summary>
    private static unsafe ushort GetInstanceNumber()
    {
        var replayManager = ContentsReplayManager.Instance();
        return replayManager != null ? replayManager->ZoneInitPacket.Instance : (ushort)0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CancelZoneSync();
        base.Dispose(disposing);
    }
}
