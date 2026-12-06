using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Microsoft.Extensions.Logging;
using System.Numerics;

namespace LaciSynchroni.UI.Components.SyncHubOverrides;

/// <summary>Opens or closes the Zone Sync zone list panel.</summary>
public record ToggleZoneSyncZoneListMessagePS : MessageBase;

/// <summary>
/// Allow/deny list of the zones PlayerSync's Zone Sync may join, laid out like DynamicBridge's zone editor
/// (ECommons TerritorySelector: category tabs ending in Other and All, filter toolbar, bordered table).
/// A side panel attached to the main window, like the service connections panel.
/// Opened by right-clicking the Zone Sync header button.
/// </summary>
internal sealed class ZoneSyncZoneListUiPS : DisposableMediatorSubscriberBase, ICompactUiSidePanel
{
    // TerritorySelector's categories that Zone Sync can be in (PlayerSync forbids duties), same order
    private enum Tab { Towns, OpenWorld, Residential, Houses, Inn, Dungeons, PvP, Other, All }

    // Forbidden: PlayerSync doesn't allow Zone Sync there; shown greyed out, no allow/deny button
    private sealed record ZoneRow(uint Id, string Name, string Zone, string Region, string IntendedUse, Tab Tab, bool Forbidden);

    private readonly ZoneSyncConfigServicePS _zoneSyncConfig;
    private readonly DalamudUtilService _dalamudUtil;
    private readonly IDataManager _gameData;
    private readonly UiSharedService _uiShared;
    private string _filter = string.Empty;
    private bool _onlyMarked;
    private List<ZoneRow> _rows = [];
    private object? _rowsBuiltFor;

    public ZoneSyncZoneListUiPS(ILogger<ZoneSyncZoneListUiPS> logger, SyncMediator mediator, ZoneSyncConfigServicePS zoneSyncConfig,
        DalamudUtilService dalamudUtil, IDataManager gameData, UiSharedService uiShared) : base(logger, mediator)
    {
        _zoneSyncConfig = zoneSyncConfig;
        _dalamudUtil = dalamudUtil;
        _gameData = gameData;
        _uiShared = uiShared;
        Mediator.Subscribe<ToggleZoneSyncZoneListMessagePS>(this, _ => IsOpen = !IsOpen);
    }

    public bool IsOpen { get; set; }

    public string WindowId => "LaciZoneSyncZonesPanel";

    public Vector2 DefaultSize => new(720, 520);

    private const string RulesHelp = "Everything is allowed by default, click to disable zone sync there";

    /// <summary>Allow/deny button. Returns whether it's denied after this frame's click.</summary>
    internal static bool DrawDenyButton(UiSharedService uiShared, string id, bool denied)
    {
        var (icon, color) = denied
            ? (FontAwesomeIcon.Times, ImGuiColors.DalamudRed)
            : (FontAwesomeIcon.Check, ImGuiColors.HealerGreen);
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            clicked = uiShared.IconButton(icon, id);
        return clicked ? !denied : denied;
    }

    public void Draw()
    {
        // title row with a close button, since the panel has no title bar
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Zone Sync zones");
        ImGui.SameLine();
        var detailed = _zoneSyncConfig.Current.DetailedZoneList;
        if (ImGui.Button(detailed ? "Simplified view" : "Detailed view"))
        {
            _zoneSyncConfig.Current.DetailedZoneList = !detailed;
            _zoneSyncConfig.Save();
        }
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - ImGui.GetFrameHeight());
        if (_uiShared.IconButton(FontAwesomeIcon.Times, "closezonepanel")) IsOpen = false;
        ImGui.Separator();

        var config = _zoneSyncConfig.Current;
        if (config.Territories.Count == 0)
        {
            UiSharedService.ColorTextWrapped("PlayerSync's zone list hasn't been downloaded yet. Turn Zone Sync on while connected to a PlayerSync server.", ImGuiColors.DalamudYellow);
            return;
        }
        BuildRowsIfNeeded(config);
        var current = _dalamudUtil.GetMapData().TerritoryId;
        if (!config.DetailedZoneList)
        {
            DrawSimple(config);
            return;
        }

        // The tabs only pick what to show; one table below them is shared by all tabs, so a tab opened
        // for the first time doesn't create a new table that lays itself out a frame late.
        Tab? selected = null;
        using (var tabBar = ImRaii.TabBar("##zonetabs"))
        {
            if (!tabBar) return;
            foreach (var tab in Enum.GetValues<Tab>())
            {
                if (tab != Tab.All && !_rows.Exists(r => r.Tab == tab)) continue;
                using var item = ImRaii.TabItem($"{TabName(tab)}###{tab}");
                if (item) selected = tab;
            }
        }
        if (selected is { } shown)
            DrawTab(shown == Tab.All ? _rows : _rows.Where(r => r.Tab == shown).ToList(), current);
    }

    /// <summary>One checkbox per tab (not All or Inns): checked when every zone in it is allowed; clicking allows or denies them all.</summary>
    private void DrawSimple(ZoneSyncConfigPS config)
    {
        foreach (var tab in Enum.GetValues<Tab>())
        {
            if (tab is Tab.All or Tab.Inn) continue;
            var ids = _rows.Where(r => r.Tab == tab && !r.Forbidden).Select(r => r.Id).ToList();
            if (ids.Count == 0) continue;
            var allowed = ids.Count(id => !config.DeniedZones.Contains(id));
            var allAllowed = allowed == ids.Count;
            // a partly denied tab shows unchecked; clicking it allows the whole tab
            if (ImGui.Checkbox($"{TabName(tab)}###simple{tab}", ref allAllowed)) _zoneSyncConfig.SetZonesDenied(ids, !allAllowed);
            if (allowed > 0 && allowed < ids.Count)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"({allowed} of {ids.Count} allowed)");
            }
        }
    }

    private void DrawTab(List<ZoneRow> rows, uint current)
    {
        var config = _zoneSyncConfig.Current;

        // toolbar, like TerritorySelector: filter, only selected, current zone, bulk actions
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        ImGui.InputTextWithHint("##zonefilter", "Filter...", ref _filter, 100);
        ImGui.SameLine();
        ImGui.Checkbox("Only denied", ref _onlyMarked);
        ImGui.SameLine();
        _uiShared.DrawHelpText(RulesHelp);

        var currentRow = _rows.Find(r => r.Id == current);
        if (currentRow is { Forbidden: false })
        {
            DrawRuleCell(currentRow, "current");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ImGuiColors.ParsedGold, $"Current: {currentRow.Name}");
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Current zone: PlayerSync doesn't allow Zone Sync here");
        }

        var visible = rows.Where(r => IsVisible(r, config)).ToList();
        var settable = visible.Where(r => !r.Forbidden).Select(r => r.Id).ToList();
        ImGui.SameLine();
        if (ImGui.Button("Allow all visible")) _zoneSyncConfig.SetZonesDenied(settable, false);
        ImGui.SameLine();
        if (ImGui.Button("Deny all visible")) _zoneSyncConfig.SetZonesDenied(settable, true);

        // fixed or proportional widths only: content-sized columns would jump when the tab (content) changes
        using var table = ImRaii.Table("##zones", 6,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY);
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn(" ", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableSetupColumn("ID", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("00000").X);
        ImGui.TableSetupColumn("Place Name", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Zone", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Region", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Intended use", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableHeadersRow();

        foreach (var row in visible)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (row.Forbidden)
            {
                ImGui.AlignTextToFramePadding();
                _uiShared.IconText(FontAwesomeIcon.Lock, ImGuiColors.DalamudGrey3);
                UiSharedService.AttachToolTip("PlayerSync doesn't allow Zone Sync here");
            }
            else
            {
                DrawRuleCell(row, "row");
            }
            using var grey = ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey3, row.Forbidden);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(row.Id.ToString());
            ImGui.TableNextColumn();
            if (row.Id == current && !row.Forbidden) ImGui.TextColored(ImGuiColors.ParsedGold, row.Name);
            else ImGui.TextUnformatted(row.Id == current ? row.Name + " (you're here)" : row.Name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Zone);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Region);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.IntendedUse);
        }
    }

    private bool IsVisible(ZoneRow row, ZoneSyncConfigPS config)
    {
        if (_onlyMarked && !config.DeniedZones.Contains(row.Id)) return false;
        if (_filter.Length == 0) return true;
        return row.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Zone.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Region.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.IntendedUse.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Id.ToString().Contains(_filter, StringComparison.Ordinal);
    }

    private void DrawRuleCell(ZoneRow row, string scope)
    {
        var denied = _zoneSyncConfig.Current.DeniedZones.Contains(row.Id);
        if (DrawDenyButton(_uiShared, scope + row.Id, denied) != denied) _zoneSyncConfig.SetZonesDenied([row.Id], !denied);
    }

    private static string TabName(Tab tab) => tab switch
    {
        Tab.Towns => "Main Cities",
        Tab.OpenWorld => "Open World",
        Tab.Residential => "Housing Wards",
        Tab.Houses => "Houses",
        Tab.Dungeons => "Dungeons",
        Tab.PvP => "PvP",
        Tab.Inn => "Inns",
        Tab.Other => "Other",
        _ => "All",
    };

    /// <summary>
    /// One row per zone in PlayerSync's list, from the game's TerritoryType sheet. Forbidden zones are only listed in the
    /// Towns/Open World/Residential/Houses/Inn tabs (e.g. the inns), not the hundreds of duties. Rebuilt when PlayerSync's list is replaced.
    /// </summary>
    private void BuildRowsIfNeeded(ZoneSyncConfigPS config)
    {
        if (ReferenceEquals(_rowsBuiltFor, config.Territories)) return;
        var sheet = _gameData.GetExcelSheet<TerritoryType>();
        var japanese = _gameData.Language == ClientLanguage.Japanese ? null : _gameData.GetExcelSheet<PlaceName>(ClientLanguage.Japanese);
        _rows = config.Territories
            .Select(t => sheet.GetRowOrDefault(t.Key) is { } row ? ToRow(row, t.Value, config.Towns, japanese) : null)
            .OfType<ZoneRow>()
            .Where(r => !r.Forbidden || r.Tab != Tab.Other)
            .OrderBy(r => r.Id)
            .ToList();
        _rowsBuiltFor = config.Territories;
    }

    private static ZoneRow? ToRow(TerritoryType territory, bool forbidden, List<uint> towns, ExcelSheet<PlaceName>? japanese)
    {
        var name = territory.PlaceName.ValueNullable?.Name.ToString();
        if (string.IsNullOrEmpty(name)) return null;
        // TerritoryIntendedUse ids as in ECommons' TerritoryIntendedUseEnum
        var (tab, use) = territory.TerritoryIntendedUse.RowId switch
        {
            0 => (Tab.Towns, "City Area"),
            1 => (Tab.OpenWorld, "Open World"),
            2 => (Tab.Inn, "Inn"),
            13 => (Tab.Residential, "Residential Area"),
            14 => (Tab.Houses, "Housing Instances"),
            var other => (Tab.Other, $"Other ({other})"),
        };
        // PlayerSync's own town list decides town vs. open world, when we have it
        if (towns.Count > 0 && tab is Tab.Towns or Tab.OpenWorld)
            tab = towns.Contains(territory.RowId) ? Tab.Towns : Tab.OpenWorld;
        // Duties (anything with a duty finder entry) and PvP.
        // 250 = Wolves' Den Pier, which Dalamud's IsPvPExcludingDen (what Zone Sync checks) doesn't count as PvP.
        var contentType = territory.ContentFinderCondition.ValueNullable?.ContentType.ValueNullable?.Name.ToString();
        if (territory.IsPvpZone && territory.RowId != 250) (tab, use) = (Tab.PvP, string.IsNullOrEmpty(contentType) ? "PvP" : contentType);
        else if (territory.ContentFinderCondition.RowId != 0) (tab, use) = (Tab.Dungeons, string.IsNullOrEmpty(contentType) ? "Duty" : contentType);
        var zone = territory.PlaceNameZone.ValueNullable?.Name.ToString() ?? string.Empty;
        // Some PlaceName rows were never translated: same text as the Japanese row (e.g. Gold Saucer's zone, row 503)
        if (japanese?.GetRowOrDefault(territory.PlaceNameZone.RowId)?.Name.ToString() == zone) zone = name;
        return new ZoneRow(territory.RowId, name, zone,
            territory.PlaceNameRegion.ValueNullable?.Name.ToString() ?? string.Empty,
            use, tab, forbidden);
    }
}
