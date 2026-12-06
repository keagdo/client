using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using LaciSynchroni.Common.Dto.CharaData;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.WebAPI;
using LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Numerics;
using System.Text;

namespace LaciSynchroni.UI.Components.SyncHubOverrides;

/// <summary>
/// Zone Sync on/off button in the main window's header. Shown only while a PlayerSync server is connected, and
/// switches Zone Sync for every connected PlayerSync server at once (the per-server setting is in its settings tab).
/// The tooltip shows the zone syncshell you're in and the area it was joined for.
/// </summary>
internal sealed class ZoneSyncHeaderButtonPS : DisposableMediatorSubscriberBase, ICompactUiHeaderButton
{
    private readonly ApiController _apiController;
    private readonly ServerConfigurationManager _serverConfigurationManager;
    private readonly ZoneSyncConfigServicePS _zoneSyncConfig;
    private readonly PairManager _pairManager;
    private readonly DalamudUtilService _dalamudUtil;
    private readonly ConcurrentDictionary<int, ZoneSyncJoinedMessagePS> _joinedLocations = new();

    public ZoneSyncHeaderButtonPS(ILogger<ZoneSyncHeaderButtonPS> logger, SyncMediator mediator, ApiController apiController,
        ServerConfigurationManager serverConfigurationManager, ZoneSyncConfigServicePS zoneSyncConfig, PairManager pairManager,
        DalamudUtilService dalamudUtil) : base(logger, mediator)
    {
        _apiController = apiController;
        _serverConfigurationManager = serverConfigurationManager;
        _zoneSyncConfig = zoneSyncConfig;
        _pairManager = pairManager;
        _dalamudUtil = dalamudUtil;

        Mediator.Subscribe<ZoneSyncJoinedMessagePS>(this, msg => _joinedLocations[msg.ServerIndex] = msg);
        Mediator.Subscribe<DisconnectedMessage>(this, msg => _joinedLocations.TryRemove(msg.ServerIndex, out _));
    }

    private IEnumerable<int> ConnectedPlayerSyncServers => _apiController.ConnectedServerIndexes
        .Where(i => _apiController.IsServerClientOfType<SyncHubClientPS>(i));

    private bool IsOn => ConnectedPlayerSyncServers.Any(i => _zoneSyncConfig.IsEnabled(ServerUri(i)));

    public bool IsShown => ConnectedPlayerSyncServers.Any();

    public FontAwesomeIcon Icon => FontAwesomeIcon.Globe;

    public Vector4? Color => IsOn ? ImGuiColors.HealerGreen : null;

    public string Tooltip
    {
        get
        {
            if (!IsOn) return "Zone Sync is OFF" + UiSharedService.TooltipSeparator + "Right-click: zone allow/deny list";

            var sb = new StringBuilder("Zone Sync is ON").Append(UiSharedService.TooltipSeparator).Append("Right-click: zone allow/deny list");
            var servers = ConnectedPlayerSyncServers.ToHashSet();
            var zoneGroups = _pairManager.GroupPairs
                .Where(g => servers.Contains(g.Key.ServerIndex)
                    && g.Key.GroupFullInfo.GID.StartsWith(SyncHubClientPS.ZoneGroupPrefix, StringComparison.Ordinal))
                .ToList();
            foreach (var (group, pairs) in zoneGroups)
            {
                sb.Append(UiSharedService.TooltipSeparator)
                    .Append("Syncshell ").Append(group.GroupFullInfo.GroupAliasOrGID).Append(": ").Append(pairs.Count).Append(" users");
                if (_joinedLocations.TryGetValue(group.ServerIndex, out var joined))
                    sb.AppendLine().Append("Joined for ").Append(DescribeLocation(joined.Location, joined.DataCenterWide));
            }

            return sb.ToString();
        }
    }

    public void OnClick()
    {
        var enable = !IsOn;
        foreach (var serverIndex in ConnectedPlayerSyncServers.ToList())
        {
            _zoneSyncConfig.SetEnabled(ServerUri(serverIndex), enable);
            Mediator.Publish(new ZoneSyncToggledMessagePS(serverIndex, enable));
        }
    }

    // shows or hides the zone list panel attached to the main window
    public void OnRightClick() => Mediator.Publish(new ToggleZoneSyncZoneListMessagePS());

    private string DescribeLocation(LocationInfo location, bool dataCenterWide)
    {
        var area = _dalamudUtil.TerritoryData.Value.GetValueOrDefault(location.TerritoryId, $"zone {location.TerritoryId}");
        var sb = new StringBuilder(area);
        if (dataCenterWide) sb.Append(" (whole data center)");
        else if (_dalamudUtil.WorldData.Value.TryGetValue((ushort)location.ServerId, out var world)) sb.Append(" (").Append(world).Append(')');
        if (location.WardId != 0) sb.Append(", ward ").Append(location.WardId);
        if (location.HouseId == 100) sb.Append(", apartments");
        else if (location.HouseId != 0) sb.Append(", plot ").Append(location.HouseId);
        if (location.RoomId != 0) sb.Append(location.WardId == 0 ? ", instance " : ", room ").Append(location.RoomId);
        return sb.ToString();
    }

    private string ServerUri(int serverIndex) => _serverConfigurationManager.GetServerByIndex(serverIndex).ServerUri;
}
