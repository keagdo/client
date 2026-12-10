using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.Common.Data.Extensions;
using LaciSynchroni.Common.Dto.Group;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.UI.Handlers;
using LaciSynchroni.WebAPI;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using System.Numerics;

namespace LaciSynchroni.UI.Components;

/// <summary>
/// "Broadcast Syncshells" folder: syncshells that players nearby broadcast, from every server that has
/// "Show broadcast Syncshells nearby" on. Reads the current list every frame, so it needs no UI refresh.
/// </summary>
public class DrawBroadcastSyncshellsFolder : IDrawFolder
{
    private const string FolderId = "__folder_broadcast_syncshells";

    private readonly ApiController _apiController;
    private readonly PairManager _pairManager;
    private readonly TagHandler _tagHandler;
    private readonly UiSharedService _uiSharedService;
    private readonly SyncMediator _mediator;
    private readonly ILogger _logger;
    // Hover state kept outside the instance: CompactUI recreates its folders on each RefreshUiMessage, which made the highlight blink
    private static readonly HashSet<string> _hoveredIds = new(StringComparer.Ordinal);

    public IImmutableList<DrawUserPair> DrawPairs => ImmutableList<DrawUserPair>.Empty;
    public int OnlinePairs => 0;
    public int TotalPairs => 0;

    public DrawBroadcastSyncshellsFolder(ApiController apiController, PairManager pairManager, TagHandler tagHandler,
        UiSharedService uiSharedService, SyncMediator mediator, ILogger logger)
    {
        _apiController = apiController;
        _pairManager = pairManager;
        _tagHandler = tagHandler;
        _uiSharedService = uiSharedService;
        _mediator = mediator;
        _logger = logger;
    }

    public void Draw()
    {
        var broadcasts = _apiController.GetBroadcastSyncshells();
        if (broadcasts.Count == 0) return;

        using var id = ImRaii.PushId(FolderId);
        var color = ImRaii.PushColor(ImGuiCol.ChildBg, ImGui.GetColorU32(ImGuiCol.FrameBgHovered), _hoveredIds.Contains(FolderId));
        using (ImRaii.Child("folder__" + FolderId, new Vector2(UiSharedService.GetWindowContentRegionWidth() - ImGui.GetCursorPosX(), ImGui.GetFrameHeight())))
        {
            ImGui.Dummy(new Vector2(0f, ImGui.GetFrameHeight()));
            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0f, 0f)))
                ImGui.SameLine();

            var icon = _tagHandler.IsGlobalTagOpen(FolderId) ? FontAwesomeIcon.CaretDown : FontAwesomeIcon.CaretRight;
            ImGui.AlignTextToFramePadding();
            _uiSharedService.IconText(icon);
            if (ImGui.IsItemClicked())
            {
                _tagHandler.ToggleGlobalTagOpen(FolderId);
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            _uiSharedService.IconText(FontAwesomeIcon.BroadcastTower);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"[{broadcasts.Count}] Broadcast Syncshells");
        }
        color.Dispose();
        SetHovered(FolderId, ImGui.IsItemHovered());
        UiSharedService.AttachToolTip("Syncshells that players around you broadcast");

        ImGui.Separator();

        if (!_tagHandler.IsGlobalTagOpen(FolderId)) return;

        using var indent = ImRaii.PushIndent(20f);
        var joined = _pairManager.Groups.ToDictionary(g => (g.Key.ServerIndex, g.Key.GroupData.GID), g => g.Value);
        foreach (var (serverIndex, syncshell) in broadcasts)
        {
            DrawSyncshell(serverIndex, syncshell, joined.GetValueOrDefault((serverIndex, syncshell.Group.GID)));
        }
    }

    /// <param name="joinedGroup">The syncshell's info when you are in it, else null.</param>
    private void DrawSyncshell(int serverIndex, BroadcastSyncshell syncshell, GroupFullInfoDto? joinedGroup)
    {
        var rowId = $"{serverIndex}-{syncshell.Group.GID}";
        using var id = ImRaii.PushId(rowId);
        var serverName = _apiController.GetServerNameByIndex(serverIndex);
        var joinIcon = joinedGroup != null ? FontAwesomeIcon.ArrowCircleLeft : FontAwesomeIcon.ArrowRightToBracket;
        bool joinHovered;

        // A child per row, like the pair rows, so the whole row highlights on hover
        var color = ImRaii.PushColor(ImGuiCol.ChildBg, ImGui.GetColorU32(ImGuiCol.FrameBgHovered), _hoveredIds.Contains(rowId));
        using (ImRaii.Child("row__" + rowId, new Vector2(UiSharedService.GetWindowContentRegionWidth() - ImGui.GetCursorPosX(), ImGui.GetFrameHeight())))
        {
            ImGui.AlignTextToFramePadding();
            _uiSharedService.IconText(FontAwesomeIcon.UsersRectangle);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(syncshell.Group.AliasOrGID);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"({serverName})");

            var buttonX = ImGui.GetWindowContentRegionMin().X + UiSharedService.GetWindowContentRegionWidth() - _uiSharedService.GetIconButtonSize(joinIcon).X;
            ImGui.SameLine(buttonX);
            if (joinedGroup == null)
            {
                if (_uiSharedService.IconButton(joinIcon))
                {
                    Join(serverIndex, syncshell);
                }
                joinHovered = ImGui.IsItemHovered();
                UiSharedService.AttachToolTip($"Join {syncshell.Group.AliasOrGID}");
            }
            else
            {
                // Same as the syncshell's own "Leave Syncshell" menu entry: CTRL+click, with the owner warning
                if (_uiSharedService.IconButton(joinIcon) && UiSharedService.CtrlPressed())
                {
                    _ = _apiController.GroupLeave(serverIndex, joinedGroup);
                }
                joinHovered = ImGui.IsItemHovered();
                UiSharedService.AttachToolTip($"You are in {syncshell.Group.AliasOrGID}. Hold CTRL and click to leave it"
                    + (string.Equals(joinedGroup.OwnerUID, _apiController.GetUidByServer(serverIndex), StringComparison.Ordinal)
                        ? Environment.NewLine + "WARNING: This action is irreversible" + Environment.NewLine + "Leaving an owned Syncshell will transfer the ownership to a random person in the Syncshell."
                        : string.Empty));
            }
        }
        color.Dispose();
        var rowHovered = ImGui.IsItemHovered();
        SetHovered(rowId, rowHovered);

        if (rowHovered && !joinHovered)
        {
            var tooltip = $"Syncshell {syncshell.Group.AliasOrGID} on {serverName}";
            if (syncshell.OwnerAliasOrUid != null) tooltip += $"{Environment.NewLine}Owner: {syncshell.OwnerAliasOrUid}";
            if (syncshell.MemberCount != null) tooltip += $"{Environment.NewLine}Members: {syncshell.MemberCount}";
            if (syncshell.BroadcastBy.Count > 0) tooltip += $"{Environment.NewLine}Broadcast by: {string.Join(", ", syncshell.BroadcastBy)}";
            UiSharedService.AttachToolTip(tooltip);
        }
    }

    private static void SetHovered(string id, bool hovered)
    {
        if (hovered) _hoveredIds.Add(id);
        else _hoveredIds.Remove(id);
    }

    private void Join(int serverIndex, BroadcastSyncshell syncshell)
    {
        var defaults = _apiController.GetDefaultPermissionsForServer(serverIndex);
        if (syncshell.JoinPassword == null || defaults == null)
        {
            _mediator.Publish(new OpenJoinSyncshellMessage(serverIndex, syncshell.Group.GID));
            return;
        }

        // Joins with your preferred default Syncshell permissions, as the join dialog does when you keep them
        var permissions = GroupUserPreferredPermissions.NoneSet;
        permissions.SetDisableSounds(defaults.DisableGroupSounds);
        permissions.SetDisableAnimations(defaults.DisableGroupAnimations);
        permissions.SetDisableVFX(defaults.DisableGroupVFX);
        _ = JoinDirectly(serverIndex, new GroupJoinDto(syncshell.Group, syncshell.JoinPassword, permissions));
    }

    private async Task JoinDirectly(int serverIndex, GroupJoinDto dto)
    {
        try
        {
            if (!await _apiController.GroupJoinFinalizeForServer(serverIndex, dto).ConfigureAwait(false))
            {
                _mediator.Publish(new NotificationMessage("Couldn't join Syncshell",
                    $"Joining {dto.Group.AliasOrGID} failed: it may be full, closed to new members, or you may be banned from it.",
                    SyncConfiguration.Models.NotificationType.Warning));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Joining broadcast syncshell {gid} on server {server} failed", dto.Group.GID, serverIndex);
        }
    }
}
