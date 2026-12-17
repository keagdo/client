using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.WebAPI;
using LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

namespace LaciSynchroni.UI.Components.SyncHubOverrides;

/// <summary>
/// "Zone Sync" tab in a PlayerSync server's settings: the on/off toggle and the state of PlayerSync's zone list.
/// The PlayerSync hub client (<see cref="SyncHubClientPS"/>) does the joining and leaving.
/// </summary>
internal sealed class ZoneSyncSettingsPS : IServerSettingsSection
{
    private readonly ApiController _apiController;
    private readonly ServerConfigurationManager _serverConfigurationManager;
    private readonly ZoneSyncConfigServicePS _zoneSyncConfig;
    private readonly UiSharedService _uiShared;
    private readonly SyncMediator _mediator;

    public ZoneSyncSettingsPS(ApiController apiController, ServerConfigurationManager serverConfigurationManager,
        ZoneSyncConfigServicePS zoneSyncConfig, UiSharedService uiShared, SyncMediator mediator)
    {
        _apiController = apiController;
        _serverConfigurationManager = serverConfigurationManager;
        _zoneSyncConfig = zoneSyncConfig;
        _uiShared = uiShared;
        _mediator = mediator;
    }

    public string Title => "Zone Sync";

    // Known once Laci has tried to connect to the server this session
    public bool IsShownFor(int serverIndex) => _apiController.IsServerClientOfType<SyncHubClientPS>(serverIndex);

    public void Draw(int serverIndex)
    {
        var serverUri = _serverConfigurationManager.GetServerByIndex(serverIndex).ServerUri;
        var enabled = _zoneSyncConfig.IsEnabled(serverUri);
        if (ImGui.Checkbox("Enable Zone Sync", ref enabled))
        {
            _zoneSyncConfig.SetEnabled(serverUri, enabled);
            _mediator.Publish(new ZoneSyncToggledMessagePS(serverIndex, enabled));
        }
        _uiShared.DrawHelpText("Joins PlayerSync's syncshell for the area you're in, so you sync with other PlayerSync users nearby." + UiSharedService.TooltipSeparator
            + "Sends your current location (world, zone, housing ward and plot, instance) to this service after each zone change." + Environment.NewLine
            + "In duties and PvP, everyone on your data center in the same instance shares one syncshell, as in PlayerSync." + Environment.NewLine
            + "Not in areas PlayerSync's zone list doesn't allow.");

        var delay = _zoneSyncConfig.Current.JoinDelaySeconds;
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Join delay (seconds)", ref delay, SyncHubClientPS.MinJoinDelaySeconds, SyncHubClientPS.MaxJoinDelaySeconds))
        {
            _zoneSyncConfig.Current.JoinDelaySeconds = delay;
            _zoneSyncConfig.Save();
        }
        _uiShared.DrawHelpText("How long to wait after arriving in a zone before joining its syncshell. Applies to all PlayerSync servers." + UiSharedService.TooltipSeparator
            + "Raise it if players don't load properly after zoning; too low may not give your PC time to unload and load the players around you.");

        ImGui.Dummy(new System.Numerics.Vector2(5));
        ImGui.TextUnformatted($"Denied zones: {_zoneSyncConfig.Current.DeniedZones.Count}. Right-click the Zone Sync button in the main window to edit them.");
        var zoneCount = _zoneSyncConfig.Current.Territories.Count;
        if (zoneCount == 0)
        {
            UiSharedService.ColorTextWrapped("PlayerSync's zone list hasn't been downloaded yet. It's downloaded while Zone Sync is on and you're connected; until then Zone Sync sends nothing.",
                ImGuiColors.DalamudYellow);
        }
        else
        {
            ImGui.TextUnformatted($"PlayerSync zone list: {zoneCount} zones, updated {_zoneSyncConfig.Current.TerritoriesFetchedUtc.ToLocalTime():g}");
        }
    }
}
