using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.SyncConfiguration.Models;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.Interop.CrashGuards;

/// <summary>
/// Tells the user when a crash guard blocked something. Each guard writes its own detailed
/// (rate-limited) log entry in every build; this adds whose character it was (logged), and in debug builds an
/// on-screen notification and a chat line. Release builds only log.
/// </summary>
// mediator and chatGui are only used in debug builds (notification and chat line), so Release flags them as unread
#pragma warning disable CS9113
public sealed class CrashGuardNotifier(ILogger<CrashGuardNotifier> logger, SyncMediator mediator, IFramework framework,
    IObjectTable objectTable, IChatGui chatGui, PairManager pairManager, ServerConfigurationManager serverConfigurationManager,
    ConcurrentPairLockService pairLockService)
#pragma warning restore CS9113
{
#if DEBUG
    // A busy venue can trigger a guard many times per frame, so notify at most this often.
    private static readonly TimeSpan NotificationInterval = TimeSpan.FromMinutes(10);
    private long _nextNotificationTicks;
#endif

    /// <summary>Safe to call from a hook detour: it only enqueues a mediator message. Debug builds only.</summary>
    public void Blocked(string what)
    {
#if DEBUG
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextNotificationTicks);
        if (now < next || Interlocked.CompareExchange(ref _nextNotificationTicks, now + (long)NotificationInterval.TotalMilliseconds, next) != next)
            return;

        mediator.Publish(new NotificationMessage("Crash prevented",
            $"Laci blocked {what} that could have crashed your game, most likely from a pair's modded animation. "
            + "That animation may not play. Details are in /xllog.",
            NotificationType.Warning, TimeSpan.FromSeconds(10)));
#endif
    }

    /// <summary>
    /// Logs whose character a blocked animation or skeleton belonged to and which service synced it; debug builds
    /// also print it to chat. Call it from the guard's rate-limited log path only. The hooks run on the framework
    /// thread, so the lookup is deferred one frame (a character still being built may not be linked to its skeleton
    /// yet). The pointers are only compared, never read, since by then they may already be gone.
    /// </summary>
    public void Identify(string what, nint animatedSkeleton, nint skeleton)
    {
        if (animatedSkeleton == nint.Zero && skeleton == nint.Zero) return;

        _ = framework.RunOnTick(() =>
        {
            try
            {
                var owner = DescribeOwner(animatedSkeleton, skeleton);
                logger.LogWarning("The blocked {What} belonged to {Owner}", what, owner);
#if DEBUG
                chatGui.Print($"[Laci debug] Crash guard blocked {what} on {owner}");
#endif
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not find whose character the blocked {What} belonged to", what);
            }
        }, delayTicks: 1);
    }

    private unsafe string DescribeOwner(nint animatedSkeleton, nint skeleton)
    {
        foreach (var obj in objectTable)
        {
            if (!OwnsSkeleton((GameObject*)obj.Address, animatedSkeleton, skeleton)) continue;

            if (obj.ObjectIndex == 0) return "your own character";
            if (obj is not IPlayerCharacter player) return $"{obj.Name.TextValue} (not a player)";

            var name = player.Name.TextValue;
            var worldId = (ushort)player.HomeWorld.RowId;
            var who = $"{name}@{player.HomeWorld.ValueNullable?.Name.ToString() ?? worldId.ToString()}";
            // The home world isn't always known on a pair: match by name and world, and only fall back to pairs
            // with an unknown world (marked as such) when none matches exactly
            var sameName = pairManager.GetOnlineUserPairsAcrossAllServers()
                .Where(p => string.Equals(p.PlayerName, name, StringComparison.Ordinal))
                .ToList();
            var pairs = sameName.Where(p => p.VisibleHomeWorldId == worldId).ToList();
            if (pairs.Count == 0)
            {
                pairs = sameName.Where(p => p.VisibleHomeWorldId == null).ToList();
                if (pairs.Count > 0) who += " (pair's home world unknown, matched by name)";
            }
            if (pairs.Count == 0) return $"{who}, not a synced pair";

            var appliedBy = pairLockService.PeekRenderLock(pairs[0].GetPlayerNameHash());
            var services = string.Join(", ", pairs.Select(p => serverConfigurationManager.GetServerByIndex(p.ServerIndex).ServerName
                + (p.ServerIndex == appliedBy ? " (applied their data)" : string.Empty)));
            return $"{who}, synced via {services}";
        }

        return "a character that is no longer loaded";
    }

    private static unsafe bool OwnsSkeleton(GameObject* obj, nint animatedSkeleton, nint skeleton)
    {
        if (obj == null || obj->DrawObject == null || obj->DrawObject->Object.GetObjectType() != FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase) return false;

        var characterSkeleton = ((CharacterBase*)obj->DrawObject)->Skeleton;
        if (characterSkeleton == null) return false;
        if ((nint)characterSkeleton == skeleton) return true;
        if (animatedSkeleton == nint.Zero || characterSkeleton->PartialSkeletons == null) return false;

        for (var i = 0; i < characterSkeleton->PartialSkeletonCount; i++)
        {
            foreach (var havokSkeleton in characterSkeleton->PartialSkeletons[i].HavokAnimatedSkeletons)
            {
                if ((nint)havokSkeleton == animatedSkeleton) return true;
            }
        }

        return false;
    }
}
