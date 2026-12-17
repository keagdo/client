using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.SyncConfiguration;
using LaciSynchroni.SyncConfiguration.Models;
using LaciSynchroni.Utils;
using LaciSynchroni.WebAPI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.PlayerData.Pairs;

/// <summary>
/// Adds "Send pair request", prefixed with the server's icon like the pair menu, to the right-click menu of players you aren't paired with, for every connected
/// server whose client supports requests by hashed content ID (see <see cref="WebAPI.SignalR.SyncHubClient.SupportsPairRequestByIdent"/>).
/// </summary>
public sealed class PairRequestContextMenu(ILogger<PairRequestContextMenu> logger, IContextMenu contextMenu, ApiController apiController,
    PairManager pairManager, ServerConfigurationManager serverManager, SyncConfigService configService, DalamudUtilService dalamudUtil,
    SyncMediator mediator, IClientState clientState) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        contextMenu.OnMenuOpened += OnMenuOpened;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        contextMenu.OnMenuOpened -= OnMenuOpened;
        return Task.CompletedTask;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (!configService.Current.EnableRightClickMenus) return;
        // Same filter as PlayerSync and Lightless: only players clicked in the world, not game windows
        if (args.AddonName != null || args.Target is not MenuTargetDefault target) return;
        if (target.TargetObject is not IPlayerCharacter player || target.TargetContentId == 0) return;
        if (player.Address == dalamudUtil.GetPlayerPtr()) return;
        // Same as Lightless: no requests in PvP or GPose
        if (clientState.IsPvPExcludingDen || clientState.IsGPosing) return;

        var hashedCid = target.TargetContentId.ToString().GetHash256();
        // Read now: the game object may be gone or reused by the time an entry is clicked
        var playerName = player.Name.TextValue;
        foreach (var serverIndex in apiController.ConnectedServerIndexes)
        {
            if (!apiController.CanSendPairRequestByIdent(serverIndex)) continue;
            var known = pairManager.PairsWithGroups.Keys.Where(p => p.ServerIndex == serverIndex && string.Equals(p.Ident, hashedCid, StringComparison.Ordinal)).ToList();
            // like Lightless: any direct pair, one-sided too, already exists (syncshell-only pairs still get the entry)
            if (known.Exists(p => p.IndividualPairStatus != IndividualPairStatus.None)) continue;
            logger.LogDebug("Adding pair request entry on server {server} for {name} (known as: {known})", serverIndex, playerName,
                known.Count == 0 ? "not paired" : string.Join(", ", known.Select(p => $"{p.UserData.AliasOrUID} {p.IndividualPairStatus}")));

            var serverName = serverManager.GetServerNameByIndex(serverIndex);
            args.AddMenuItem(new MenuItem()
            {
                Name = new SeStringBuilder().AddText("Send pair request").Build(),
                OnClicked = a => _ = SendAsync(serverIndex, serverName, hashedCid, playerName),
                UseDefaultPrefix = false,
                Prefix = serverManager.GetContextMenuPrefix(serverIndex),
                PrefixColor = 526, // the pair menu's default blue: there's no render-lock state for an unpaired player
            });
        }
    }

    private async Task SendAsync(int serverIndex, string serverName, string hashedCid, string playerName)
    {
        try
        {
            await apiController.SendPairRequestByIdent(serverIndex, hashedCid).ConfigureAwait(false);
            mediator.Publish(new NotificationMessage("Pair request sent", $"Sent a pair request to {playerName} on {serverName}.", NotificationType.Info));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to send pair request on {server}", serverName);
            mediator.Publish(new NotificationMessage("Pair request failed", $"Could not send a pair request on {serverName}. See /xllog for details.",
                NotificationType.Error));
        }
    }
}
