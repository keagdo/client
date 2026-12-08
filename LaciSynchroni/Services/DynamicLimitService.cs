using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Events;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration;
using LaciSynchroni.SyncConfiguration.Configurations;
using LaciSynchroni.SyncConfiguration.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LaciSynchroni.Services;

/// <summary>
/// Dynamic limits: while the frame rate is below a target, or more than N players nearby show their mods, the
/// "worst" visible players (by the chosen order) are filtered or paused, following the "Filter, don't Pause" option.
/// They come back one at a time once there is room again. To keep camera moves from swapping people back and forth,
/// there is at most one change per check, a player keeps a change for a minimum time, and a swap needs a margin.
/// </summary>
public sealed class DynamicLimitService : DisposableMediatorSubscriberBase, IHostedService
{
    private readonly PlayerPerformanceConfigService _configService;
    private readonly PlayerPerformanceService _performanceService;
    private readonly PairManager _pairManager;
    private readonly DalamudUtilService _dalamudUtil;

    // pairs held vanilla by us (filter mode); pairs paused by us live in AutoPauses with AutoPauseReason.Dynamic
    private readonly HashSet<string> _filtered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastChange = new(StringComparer.Ordinal);
    private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
    private int _frames;
    private long _belowSince = -1, _aboveSince = -1, _nextStep;
    // how many players may show mods because of the FPS target; null = no FPS limit right now
    private int? _fpsAllowance;

    public DynamicLimitService(ILogger<DynamicLimitService> logger, SyncMediator mediator, PlayerPerformanceConfigService configService,
        PlayerPerformanceService performanceService, PairManager pairManager, DalamudUtilService dalamudUtil) : base(logger, mediator)
    {
        _configService = configService;
        _performanceService = performanceService;
        _pairManager = pairManager;
        _dalamudUtil = dalamudUtil;
    }

    public float Fps { get; private set; }
    public int LimitedCount { get; private set; }
    public int? Allowed { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Mediator.Subscribe<PriorityFrameworkUpdateMessage>(this, _ => CountFrame());
        Mediator.Subscribe<DelayedFrameworkUpdateMessage>(this, _ => Step());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Mediator.UnsubscribeAll(this);
        return Task.CompletedTask;
    }

    private void CountFrame()
    {
        _frames++;
        if (_fpsWatch.ElapsedMilliseconds < 1000) return;
        Fps = _frames * 1000f / _fpsWatch.ElapsedMilliseconds;
        _frames = 0;
        _fpsWatch.Restart();
    }

    private sealed record Candidate(Pair Pair, string Key, float Badness, bool Limited, AutoPauseEntry? PausedEntry);

    // Runs on the framework thread about once a second.
    private void Step()
    {
        var config = _configService.Current;
        long now = Environment.TickCount64;
        if (now < _nextStep || _dalamudUtil.IsZoning || _dalamudUtil.IsInCutscene || _dalamudUtil.IsInGpose) return;
        _nextStep = now + Math.Max(1, config.DynamicCheckSeconds) * 1000L;

        var candidates = GetCandidates(config, out var exemptLimited);
        LimitedCount = candidates.Count(c => c.Limited);

        // exemptions changed or the feature is off: give players back, one per check
        if (exemptLimited != null && CanChange(exemptLimited.Key, now, config))
        {
            Lift(exemptLimited, now, "exempt");
            return;
        }

        if (!config.DynamicLimitsEnabled)
        {
            _fpsAllowance = null;
            Allowed = null;
            var any = candidates.FirstOrDefault(c => c.Limited);
            if (any != null) Lift(any, now, "dynamic limits turned off");
            return;
        }

        var active = candidates.Where(c => !c.Limited).OrderBy(c => c.Badness).ToList();
        var limited = candidates.Where(c => c.Limited).OrderBy(c => c.Badness).ToList();

        UpdateFpsAllowance(config, now, active.Count, limited.Count);
        int? allowed = config.DynamicMaxModdedEnabled ? Math.Max(0, config.DynamicMaxModded) : null;
        if (config.DynamicFpsEnabled && _fpsAllowance is int fpsAllowed)
            allowed = Math.Min(allowed ?? int.MaxValue, fpsAllowed);
        Allowed = allowed;

        var worstActive = active.LastOrDefault(c => CanChange(c.Key, now, config));
        var bestLimited = limited.FirstOrDefault(c => CanChange(c.Key, now, config));

        if (allowed is int max && active.Count > max)
        {
            if (worstActive != null) Limit(worstActive, now, config);
        }
        else if (bestLimited != null && (allowed == null || active.Count < allowed))
        {
            Lift(bestLimited, now, "there is room again");
        }
        else if (bestLimited != null && worstActive != null
            && bestLimited.Badness * (1 + config.DynamicSwapMarginPercent / 100f) < worstActive.Badness)
        {
            // someone now ranks clearly better than a shown player: swap them
            Limit(worstActive, now, config);
            Lift(bestLimited, now, "ranks better than a shown player");
        }
    }

    private void UpdateFpsAllowance(PlayerPerformanceConfig config, long now, int activeCount, int limitedCount)
    {
        // the game caps the FPS of an inactive window: that's not a reason to filter anyone
        if (!config.DynamicFpsEnabled || !GameWindowIsActive())
        {
            _belowSince = _aboveSince = -1;
            if (!config.DynamicFpsEnabled) _fpsAllowance = null;
            return;
        }

        long hold = Math.Max(1, config.DynamicCheckSeconds) * 1000L;
        if (Fps < config.DynamicFpsTarget)
        {
            _aboveSince = -1;
            if (_belowSince < 0) _belowSince = now;
            else if (now - _belowSince >= hold)
            {
                _fpsAllowance = Math.Max(0, Math.Min(_fpsAllowance ?? activeCount, activeCount) - 1);
                _belowSince = now;
            }
        }
        else if (Fps >= config.DynamicFpsTarget + config.DynamicFpsHeadroom)
        {
            _belowSince = -1;
            if (_aboveSince < 0) _aboveSince = now;
            else if (_fpsAllowance != null && now - _aboveSince >= Math.Max(1, config.DynamicMinSwitchSeconds) * 1000L)
            {
                _fpsAllowance++;
                if (_fpsAllowance >= activeCount + limitedCount) _fpsAllowance = null;
                _aboveSince = now;
            }
        }
        else
        {
            _belowSince = _aboveSince = -1; // between target and target + headroom: hold steady
        }
    }

    private unsafe List<Candidate> GetCandidates(PlayerPerformanceConfig config, out Candidate? exemptLimited)
    {
        exemptLimited = null;
        var camera = CameraManager.Instance()->CurrentCamera;
        Vector3 cameraPos = camera == null ? Vector3.Zero : new(camera->Position.X, camera->Position.Y, camera->Position.Z);
        List<Candidate> result = [];

        Dictionary<string, AutoPauseEntry> pausedByUs;
        lock (config.AutoPauses)
            pausedByUs = config.AutoPauses.Where(e => e.Value.Reason == AutoPauseReason.Dynamic).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);

        foreach (var pair in _pairManager.GetOnlineUserPairsAcrossAllServers())
        {
            var key = TimedPauseService.Key(pair.ServerIndex, pair.UserData.UID);
            pausedByUs.TryGetValue(key, out var pausedEntry);
            bool filteredByUs = _filtered.Contains(key);

            nint address;
            if (pausedEntry != null)
            {
                if (!pair.IsPaused) continue; // unpaused by hand; AutoPauseService drops the entry
                address = string.IsNullOrEmpty(pausedEntry.Ident) ? nint.Zero : _dalamudUtil.FindPlayerByNameHash(pausedEntry.Ident).Address;
            }
            else
            {
                // only the server that draws this player may change them, and never someone filtered by the auto-pause limits
                if (!pair.IsVisible || pair.IsPaused || pair.RenderLockOwner != pair.ServerIndex) continue;
                if (pair.IsFiltered && !filteredByUs) continue;
                address = pair.PlayerAddress;
            }
            if (address == nint.Zero) continue;

            bool limited = pausedEntry != null || filteredByUs;
            var chara = (Character*)address;
            var position = new Vector3(chara->GameObject.Position.X, chara->GameObject.Position.Y, chara->GameObject.Position.Z);
            var candidate = new Candidate(pair, key, Badness(config, pair, pausedEntry, Vector3.Distance(cameraPos, position)), limited, pausedEntry);

            if (IsExempt(config, pair, chara))
            {
                if (limited) exemptLimited ??= candidate;
                continue;
            }
            result.Add(candidate);
        }
        return result;
    }

    private static unsafe bool IsCharacterExempt(PlayerPerformanceConfig config, Character* chara) =>
        (config.DynamicExemptParty && (chara->IsPartyMember || chara->IsAllianceMember))
        || (config.DynamicExemptFriends && chara->IsFriend);

    private unsafe bool IsExempt(PlayerPerformanceConfig config, Pair pair, Character* chara)
    {
        if (config.DynamicExemptWhitelist && config.UIDsToIgnore.Exists(uid => string.Equals(uid, pair.UserData.UID, StringComparison.Ordinal)
                || string.Equals(uid, pair.UserData.Alias, StringComparison.Ordinal)))
            return true;
        if (config.DynamicExemptPreferred && pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky)) return true;
        return IsCharacterExempt(config, chara) || _performanceService.IsExempt(pair);
    }

    // bigger = goes first
    private static float Badness(PlayerPerformanceConfig config, Pair pair, AutoPauseEntry? paused, float distance)
    {
        float vramMiB = Math.Max(0, paused?.VramBytes ?? pair.LastAppliedApproximateVRAMBytes) / 1048576f;
        float tris = Math.Max(0, paused?.Triangles ?? pair.LastAppliedDataTris);
        return config.DynamicOrder switch
        {
            DynamicLimitOrder.Vram => vramMiB,
            DynamicLimitOrder.Triangles => tris,
            DynamicLimitOrder.Combined => distance * Math.Max(1f, vramMiB),
            _ => distance,
        };
    }

    private bool CanChange(string key, long now, PlayerPerformanceConfig config) =>
        !_lastChange.TryGetValue(key, out var last) || now - last >= Math.Max(0, config.DynamicMinSwitchSeconds) * 1000L;

    private void Limit(Candidate c, long now, PlayerPerformanceConfig config)
    {
        _lastChange[c.Key] = now;
        Logger.LogDebug("Dynamic limits: limiting {uid} (score {badness:F1}, {fps:F0} fps)", c.Pair.UserData.AliasOrUID, c.Badness, Fps);
        Mediator.Publish(new EventMessage(new Event(c.Pair.PlayerName, c.Pair.UserData, nameof(DynamicLimitService), EventSeverity.Informational,
            $"Dynamic limits: {(config.FilterInsteadOfPausing ? "filtered" : "paused")} ({Fps:F0} fps)")));

        var entry = new AutoPauseEntry
        {
            ServerIndex = c.Pair.ServerIndex,
            Uid = c.Pair.UserData.UID,
            PlayerName = c.Pair.PlayerName ?? string.Empty,
            Ident = c.Pair.Ident,
            Reason = AutoPauseReason.Dynamic,
            PausedAtUtc = DateTime.UtcNow,
            VramBytes = c.Pair.LastAppliedApproximateVRAMBytes >= 0 ? c.Pair.LastAppliedApproximateVRAMBytes : null,
            Triangles = c.Pair.LastAppliedDataTris >= 0 ? c.Pair.LastAppliedDataTris : null,
        };

        if (config.FilterInsteadOfPausing)
        {
            _filtered.Add(c.Key);
            _ = c.Pair.SetDynamicLimitAsync(entry); // kept on the handler, not saved: it isn't a server pause
            return;
        }

        lock (config.AutoPauses) config.AutoPauses[c.Key] = entry;
        _configService.Save();
        Mediator.Publish(new PauseMessage(c.Pair.ServerIndex, c.Pair.UserData));
    }

    private void Lift(Candidate c, long now, string why)
    {
        _lastChange[c.Key] = now;
        Logger.LogDebug("Dynamic limits: lifting {uid}: {why}", c.Pair.UserData.AliasOrUID, why);
        Mediator.Publish(new EventMessage(new Event(c.Pair.PlayerName, c.Pair.UserData, nameof(DynamicLimitService), EventSeverity.Informational,
            $"Dynamic limits lifted: {why}")));

        if (c.PausedEntry != null)
        {
            var config = _configService.Current;
            lock (config.AutoPauses) config.AutoPauses.Remove(c.Key);
            _configService.Save();
            Mediator.Publish(new UnpauseMessage(c.Pair.ServerIndex, c.Pair.UserData));
            return;
        }
        _filtered.Remove(c.Key);
        _ = c.Pair.SetDynamicLimitAsync(null);
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    private static bool GameWindowIsActive()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == Environment.ProcessId;
    }
}
