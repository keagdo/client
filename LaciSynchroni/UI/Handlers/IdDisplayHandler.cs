using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using LaciSynchroni.Common.Dto.Group;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.SyncConfiguration;

namespace LaciSynchroni.UI.Handlers;

public class IdDisplayHandler
{
    private readonly SyncConfigService _syncConfigService;
    private readonly SyncMediator _mediator;
    private readonly ServerConfigurationManager _serverManager;
    private readonly Dictionary<string, bool> _showIdForEntry = new(StringComparer.Ordinal);
    private string _editComment = string.Empty;
    private string _editEntry = string.Empty;
    private bool _editIsUid = false;
    private string _lastMouseOverUid = string.Empty;
    private bool _popupShown = false;
    private int _lastHoverFrame;
    private DateTime? _popupTime;

    public IdDisplayHandler(SyncMediator mediator, ServerConfigurationManager serverManager, SyncConfigService syncConfigService)
    {
        _mediator = mediator;
        _serverManager = serverManager;
        _syncConfigService = syncConfigService;
    }

    public void DrawGroupText(int serverIndex, string id, GroupFullInfoDto group, float textPosX, Func<float> editBoxWidth)
    {
        ImGui.SameLine(textPosX);
        (bool textIsUid, string playerText) = GetGroupText(serverIndex, group);
        if (!string.Equals(_editEntry, group.GID, StringComparison.Ordinal))
        {
            ImGui.AlignTextToFramePadding();

            using (ImRaii.PushFont(UiBuilder.MonoFont, textIsUid))
                ImGui.TextUnformatted(playerText);

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                var prevState = textIsUid;
                if (_showIdForEntry.ContainsKey(group.GID))
                {
                    prevState = _showIdForEntry[group.GID];
                }
                _showIdForEntry[group.GID] = !prevState;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                if (_editIsUid)
                {
                    _serverManager.SetNoteForUid(serverIndex, _editEntry, _editComment, save: true);
                }
                else
                {
                    _serverManager.SetNoteForGid(serverIndex, _editEntry, _editComment, save: true);
                }

                _editComment = _serverManager.GetNoteForGid(serverIndex, group.GID) ?? string.Empty;
                _editEntry = group.GID;
                _editIsUid = false;
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();

            ImGui.SetNextItemWidth(editBoxWidth.Invoke());
            if (ImGui.InputTextWithHint("", "Name/Notes", ref _editComment, 255, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                _serverManager.SetNoteForGid(serverIndex, group.GID, _editComment, save: true);
                _editEntry = string.Empty;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                _editEntry = string.Empty;
            }
            UiSharedService.AttachToolTip("Hit ENTER to save\nRight click to cancel");
        }
    }

    public void DrawPairText(string id, Pair pair, float textPosX, Func<float> editBoxWidth)
    {
        ImGui.SameLine(textPosX);
        (bool textIsUid, string playerText) = GetPlayerText(pair);
        if (!string.Equals(_editEntry, pair.UserData.UID, StringComparison.Ordinal))
        {
            ImGui.AlignTextToFramePadding();

            using (ImRaii.PushFont(UiBuilder.MonoFont, textIsUid)) ImGui.TextUnformatted(playerText);

            DrawProfileHover(id, pair, ImGui.IsItemHovered(), "Left click to switch between UID display and nick" + Environment.NewLine
                + "Right click to change nick for " + pair.UserData.AliasOrUID + Environment.NewLine
                + "Middle Mouse Button to open their profile in a separate window");

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                var prevState = textIsUid;
                if (_showIdForEntry.ContainsKey(pair.UserData.UID))
                {
                    prevState = _showIdForEntry[pair.UserData.UID];
                }
                _showIdForEntry[pair.UserData.UID] = !prevState;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                if (_editIsUid)
                {
                    _serverManager.SetNoteForUid(pair.ServerIndex, _editEntry, _editComment, save: true);
                }
                else
                {
                    _serverManager.SetNoteForGid(pair.ServerIndex, _editEntry, _editComment, save: true);
                }

                _editComment = pair.GetNote() ?? string.Empty;
                _editEntry = pair.UserData.UID;
                _editIsUid = true;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Middle))
            {
                _mediator.Publish(new ProfileOpenStandaloneMessage(pair));
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();

            ImGui.SetNextItemWidth(editBoxWidth.Invoke());
            if (ImGui.InputTextWithHint("##" + pair.UserData.UID, "Nick/Notes", ref _editComment, 255, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                _serverManager.SetNoteForUid(pair.ServerIndex, pair.UserData.UID, _editComment);
                _editEntry = string.Empty;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                _editEntry = string.Empty;
            }
            UiSharedService.AttachToolTip("Hit ENTER to save\nRight click to cancel");
        }
    }

    public (bool isGid, string text) GetGroupText(int serverIndex, GroupFullInfoDto group)
    {
        var textIsGid = true;
        bool showUidInsteadOfName = ShowGidInsteadOfName(group);
        string? groupText = _serverManager.GetNoteForGid(serverIndex, group.GID);
        if (!showUidInsteadOfName && groupText != null)
        {
            if (string.IsNullOrEmpty(groupText))
            {
                groupText = group.GroupAliasOrGID;
            }
            else
            {
                textIsGid = false;
            }
        }
        else
        {
            groupText = group.GroupAliasOrGID;
        }

        return (textIsGid, groupText!);
    }

    public (bool isUid, string text) GetPlayerText(Pair pair)
    {
        var textIsUid = true;
        bool showUidInsteadOfName = ShowUidInsteadOfName(pair);
        string? playerText = _serverManager.GetNoteForUid(pair.ServerIndex, pair.UserData.UID);
        if (!showUidInsteadOfName && playerText != null)
        {
            if (string.IsNullOrEmpty(playerText))
            {
                playerText = pair.UserData.AliasOrUID;
            }
            else
            {
                textIsUid = false;
            }
        }
        else
        {
            playerText = pair.UserData.AliasOrUID;
        }

        if (_syncConfigService.Current.ShowCharacterNameInsteadOfNotesForVisible && pair.IsVisible && !showUidInsteadOfName)
        {
            playerText = pair.PlayerName;
            textIsUid = false;
            if (_syncConfigService.Current.PreferNotesOverNamesForVisible)
            {
                var note = pair.GetNote();
                if (note != null)
                {
                    playerText = note;
                }
            }
        }

        return (textIsUid, playerText!);
    }

    // The hovered row can vanish or move (pair went offline, folder collapsed) before it reports "unhovered",
    // so the popout asks every frame and closes itself once no row has been hovered for a couple of frames.
    // Resets the hover state when it returns true.
    internal bool ResetIfHoverLost()
    {
        if (ImGui.GetFrameCount() - _lastHoverFrame <= 2) return false;
        _lastMouseOverUid = string.Empty;
        _popupShown = false;
        return true;
    }

    internal void Clear()
    {
        _editEntry = string.Empty;
        _editComment = string.Empty;
    }

    // opens the profile popout for pair after the profile delay while hovered (showing tooltip until then), closes it when unhovered
    internal void DrawProfileHover(string id, Pair pair, bool hovered, string? tooltip)
    {
        if (hovered)
        {
            if (!string.Equals(_lastMouseOverUid, id))
            {
                // Moved straight from another row. If that row is drawn after this one, its "unhovered" branch no longer
                // matches _lastMouseOverUid and would never close its popout, so close it here.
                if (_popupShown)
                {
                    _mediator.Publish(new ProfilePopoutToggle(Pair: null));
                    _popupShown = false;
                }
                _popupTime = DateTime.UtcNow.AddSeconds(_syncConfigService.Current.ProfileDelay);
            }

            _lastMouseOverUid = id;
            _lastHoverFrame = ImGui.GetFrameCount();

            if (_popupTime > DateTime.UtcNow || !_syncConfigService.Current.ProfilesShow)
            {
                if (tooltip != null) ImGui.SetTooltip(tooltip);
            }
            else if (_popupTime < DateTime.UtcNow && !_popupShown)
            {
                _popupShown = true;
                _mediator.Publish(new ProfilePopoutToggle(pair));
            }
        }
        else
        {
            if (string.Equals(_lastMouseOverUid, id))
            {
                _mediator.Publish(new ProfilePopoutToggle(Pair: null));
                _lastMouseOverUid = string.Empty;
                _popupShown = false;
            }
        }
    }

    internal void OpenProfile(Pair entry)
    {
        _mediator.Publish(new ProfileOpenStandaloneMessage(entry));
    }

    private bool ShowGidInsteadOfName(GroupFullInfoDto group)
    {
        _showIdForEntry.TryGetValue(group.GID, out var showidInsteadOfName);

        return showidInsteadOfName;
    }

    private bool ShowUidInsteadOfName(Pair pair)
    {
        _showIdForEntry.TryGetValue(pair.UserData.UID, out var showidInsteadOfName);

        return showidInsteadOfName;
    }
}