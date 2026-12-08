using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Events;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration;
using LaciSynchroni.SyncConfiguration.Models;
using LaciSynchroni.Utils;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.Services;

/// <summary>
/// Keeps automatic pauses (PlayerPerformanceConfig.AutoPauses) in step with the settings:
/// re-checks everyone when the Performance settings change, unpauses those who now fit, handles "Allow for",
/// starts the grace period after a manual unpause and tracks who of the auto-paused is nearby (for the folder).
/// </summary>
public sealed class AutoPauseService : DisposableMediatorSubscriberBase, IHostedService
{
    private static readonly TimeSpan UnpauseSpacing = TimeSpan.FromMilliseconds(250);
    private readonly PlayerPerformanceConfigService _configService;
    private readonly PlayerPerformanceService _performanceService;
    private readonly PairManager _pairManager;
    private readonly DalamudUtilService _dalamudUtil;
    // keys whose pair is missing while their server has other pairs online, and since when
    private readonly Dictionary<string, DateTime> _missingSince = new(StringComparer.Ordinal);
    private CancellationTokenSource _recheckCts = new();

    public AutoPauseService(ILogger<AutoPauseService> logger, SyncMediator mediator, PlayerPerformanceConfigService configService,
        PlayerPerformanceService performanceService, PairManager pairManager, DalamudUtilService dalamudUtil) : base(logger, mediator)
    {
        _configService = configService;
        _performanceService = performanceService;
        _pairManager = pairManager;
        _dalamudUtil = dalamudUtil;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Mediator.Subscribe<PerformanceSettingsChangedMessage>(this, _ => ScheduleRecheck());
        Mediator.Subscribe<DelayedFrameworkUpdateMessage>(this, _ => Tick());
        Mediator.Subscribe<AllowAutoPausedPairMessage>(this, msg => AllowFor(msg.ServerIndex, msg.UserData.UID));
        Mediator.Subscribe<UnpauseAllPausedPairsMessage>(this, msg => { _ = UnpauseAllAsync(); });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Mediator.UnsubscribeAll(this);
        _recheckCts.Cancel();
        return Task.CompletedTask;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _recheckCts.CancelDispose();
    }

    private Dictionary<string, AutoPauseEntry> Entries => _configService.Current.AutoPauses;

    private List<KeyValuePair<string, AutoPauseEntry>> Snapshot()
    {
        lock (Entries) return Entries.ToList();
    }

    // Sliders save on every tick: wait until the settings have been quiet for 2s.
    private void ScheduleRecheck()
    {
        _recheckCts = _recheckCts.CancelRecreate();
        var token = _recheckCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                await RecheckAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* settings changed again */ }
            catch (Exception ex) { Logger.LogWarning(ex, "Auto pause re-check failed"); }
        }, token);
    }

    private async Task RecheckAsync(CancellationToken token)
    {
        // Only the checks run: reapplying everyone at once crashed the game.
        Logger.LogDebug("Performance settings changed, checking visible pairs against the pause thresholds");
        foreach (var pair in _pairManager.GetOnlineUserPairsAcrossAllServers().Where(p => p.IsVisible))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // a filtered player is applied or reverted right away: spread those out like the unpauses below
                if (await pair.RecheckPauseThresholdsAsync().ConfigureAwait(false))
                    await Task.Delay(UnpauseSpacing, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Logger.LogWarning(ex, "Pause threshold re-check failed for {pair}", pair.UserData.AliasOrUID); }
        }

        foreach (var (key, entry) in Snapshot())
        {
            token.ThrowIfCancellationRequested();
            var pair = _pairManager.GetPairByUID(entry.ServerIndex, entry.Uid);
            if (pair == null)
            {
                entry.RecheckWhenConnected = true; // server not connected: decide once it is
                continue;
            }
            bool filter = _performanceService.FilterInsteadOfPausing;
            if (!pair.IsPaused || (!filter && _performanceService.StillExceeds(entry, pair))) continue;

            // in filter mode nobody stays paused: their data is filtered once it arrives
            Unpause(key, entry, pair, filter ? "filtered instead of paused" : "no longer exceeds your auto pause settings");
            await Task.Delay(UnpauseSpacing, token).ConfigureAwait(false); // spread out the downloads and redraws that follow
        }
    }

    private void Tick()
    {
        var config = _configService.Current;
        bool save = false, nearbyChanged = false;
        var now = DateTime.UtcNow;

        foreach (var (key, entry) in Snapshot())
        {
            var pair = _pairManager.GetPairByUID(entry.ServerIndex, entry.Uid);
            if (pair == null)
            {
                if (PairGone(key, entry.ServerIndex))
                {
                    lock (Entries) Entries.Remove(key);
                    save = true;
                    nearbyChanged |= entry.Nearby;
                }
                continue;
            }
            _missingSince.Remove(key);

            if (pair.IsPaused)
            {
                if (!entry.Confirmed) { entry.Confirmed = true; save = true; }
                if (entry.RecheckWhenConnected)
                {
                    entry.RecheckWhenConnected = false;
                    if (_performanceService.FilterInsteadOfPausing)
                        Unpause(key, entry, pair, "filtered instead of paused");
                    else if (!_performanceService.StillExceeds(entry, pair))
                        Unpause(key, entry, pair, "no longer exceeds your auto pause settings");
                }
            }
            else if (entry.Confirmed || now - entry.PausedAtUtc > TimeSpan.FromMinutes(1))
            {
                // unpaused without us (by hand, or the pause never went through)
                lock (Entries) Entries.Remove(key);
                if (entry.Confirmed && config.AutoPauseGraceMinutes > 0)
                {
                    lock (config.AutoPauseExemptUntil) config.AutoPauseExemptUntil[key] = now.AddMinutes(config.AutoPauseGraceMinutes);
                    Logger.LogDebug("{uid} was unpaused by hand, no auto pause for {min} minutes", entry.Uid, config.AutoPauseGraceMinutes);
                }
                save = true;
                nearbyChanged |= entry.Nearby;
                continue;
            }

            bool nearby = pair.IsPaused && !string.IsNullOrEmpty(entry.Ident) && _dalamudUtil.FindPlayerByNameHash(entry.Ident).Address != nint.Zero;
            if (nearby != entry.Nearby)
            {
                entry.Nearby = nearby;
                nearbyChanged = true;
            }
        }

        lock (config.AutoPauseExemptUntil)
        {
            foreach (var key in config.AutoPauseExemptUntil.Where(e => e.Value <= now).Select(e => e.Key).ToList())
            {
                config.AutoPauseExemptUntil.Remove(key);
                save = true;
            }
        }

        if (save) _configService.Save();
        if (nearbyChanged) Mediator.Publish(new RefreshUiMessage());
    }

    // Unpaired or left the syncshell: the entry would stay forever. Missing for 5+ min while the server has other pairs online
    // counts as gone (the delay covers the pair list still loading after a connect).
    private bool PairGone(string key, int serverIndex)
    {
        if (_pairManager.GetOnlineUserPairs(serverIndex).Count == 0)
        {
            _missingSince.Remove(key);
            return false;
        }
        if (!_missingSince.TryGetValue(key, out var since))
        {
            _missingSince[key] = DateTime.UtcNow;
            return false;
        }
        if (DateTime.UtcNow - since < TimeSpan.FromMinutes(5)) return false;
        _missingSince.Remove(key);
        Logger.LogDebug("Auto pause {key} dropped: no such pair on server {server}", key, serverIndex);
        return true;
    }

    private void AllowFor(int serverIndex, string uid)
    {
        var config = _configService.Current;
        var key = TimedPauseService.Key(serverIndex, uid);
        lock (config.AutoPauseExemptUntil) config.AutoPauseExemptUntil[key] = DateTime.UtcNow.AddMinutes(config.AllowForMinutes);

        AutoPauseEntry? entry;
        lock (Entries) Entries.TryGetValue(key, out entry);
        var pair = _pairManager.GetPairByUID(serverIndex, uid);
        if (entry != null && pair != null)
            Unpause(key, entry, pair, $"allowed for {PlayerPerformanceService.FormatMinutes(config.AllowForMinutes)}");
        else
        {
            _configService.Save();
            // filtered (not paused): run their held data through the checks again, which now pass because of the exemption
            if (pair?.FilterInfo != null) _ = pair.RecheckPauseThresholdsAsync();
        }
    }

    /// <summary>
    /// Unpauses every pair the user has paused, manual pauses included. Auto pause catches anyone still over a limit.
    /// </summary>
    private async Task UnpauseAllAsync()
    {
        var config = _configService.Current;
        var paused = _pairManager.PairsWithGroups.Keys.Where(p => p.IsPaused).ToList();
        Logger.LogInformation("Unpausing all {count} paused pairs", paused.Count);
        lock (Entries) Entries.Clear();
        lock (config.TimedPauses) config.TimedPauses.Clear();
        _configService.Save();
        Mediator.Publish(new RefreshUiMessage());

        foreach (var pair in paused)
        {
            Mediator.Publish(new UnpauseMessage(pair.ServerIndex, pair.UserData));
            await Task.Delay(UnpauseSpacing).ConfigureAwait(false); // spread out the downloads and redraws that follow
        }
        Mediator.Publish(new NotificationMessage("Unpaused everyone", $"Unpaused {paused.Count} paused players.", NotificationType.Info));
    }

    private void Unpause(string key, AutoPauseEntry entry, Pair pair, string why)
    {
        var config = _configService.Current;
        lock (Entries) Entries.Remove(key);
        lock (config.TimedPauses) config.TimedPauses.Remove(key);
        _configService.Save();

        Logger.LogInformation("Unpausing auto-paused {uid} on server {server}: {why}", entry.Uid, entry.ServerIndex, why);
        Mediator.Publish(new EventMessage(new Event(entry.PlayerName, pair.UserData, nameof(AutoPauseService), EventSeverity.Informational,
            $"Automatically unpaused: {why}")));
        Mediator.Publish(new UnpauseMessage(entry.ServerIndex, pair.UserData));
        if (entry.Nearby) Mediator.Publish(new RefreshUiMessage());
    }
}
