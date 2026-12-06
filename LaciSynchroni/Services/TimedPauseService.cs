using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.Services;

/// <summary>
/// Unpauses pairs whose timed pause (PlayerPerformanceConfig.TimedPauses) has run out.
/// An entry waits until its pair is known again (server connected), and is dropped if the pair was already unpaused by hand.
/// </summary>
public class TimedPauseService : DisposableMediatorSubscriberBase, IHostedService
{
    private readonly PlayerPerformanceConfigService _configService;
    private readonly PairManager _pairManager;
    // keys whose pair has been seen paused; one later seen unpaused was unpaused by hand, so its timer must not unpause a later pause
    private readonly HashSet<string> _seenPaused = new(StringComparer.Ordinal);
    // keys whose pair is missing while their server has other pairs online, and since when
    private readonly Dictionary<string, DateTime> _missingSince = new(StringComparer.Ordinal);

    public TimedPauseService(ILogger<TimedPauseService> logger, SyncMediator mediator,
        PlayerPerformanceConfigService configService, PairManager pairManager) : base(logger, mediator)
    {
        _configService = configService;
        _pairManager = pairManager;
    }

    // shortcut: keyed by server index, so deleting a server from the list can point an old entry at another server; worst case one wrong unpause
    public static string Key(int serverIndex, string uid) => $"{serverIndex}|{uid}";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Mediator.Subscribe<DelayedFrameworkUpdateMessage>(this, _ => UnpauseExpired());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Mediator.UnsubscribeAll(this);
        return Task.CompletedTask;
    }

    private void UnpauseExpired()
    {
        var pauses = _configService.Current.TimedPauses;
        List<string> done = [];
        lock (pauses)
        {
            if (pauses.Count == 0) return;
            var now = DateTime.UtcNow;
            foreach (var (key, until) in pauses)
            {
                if (until > now)
                {
                    DropIfUnpausedByHand(key);
                    continue;
                }
                var parts = key.Split('|', 2);
                if (parts.Length != 2 || !int.TryParse(parts[0], out var serverIndex))
                {
                    done.Add(key);
                    continue;
                }

                var pair = _pairManager.GetPairByUID(serverIndex, parts[1]);
                if (pair == null)
                {
                    if (PairGone(key, serverIndex)) done.Add(key);
                    continue; // not connected yet, try again later
                }
                _missingSince.Remove(key);
                if (pair.IsPaused)
                {
                    Logger.LogInformation("Timed pause for {uid} on server {server} ran out, unpausing", parts[1], serverIndex);
                    // ours, not a manual unpause: no grace period
                    lock (_configService.Current.AutoPauses) _configService.Current.AutoPauses.Remove(key);
                    Mediator.Publish(new UnpauseMessage(serverIndex, pair.UserData));
                }
                done.Add(key);
            }

            done.ForEach(k => { pauses.Remove(k); _seenPaused.Remove(k); _missingSince.Remove(k); });
            _seenPaused.IntersectWith(pauses.Keys);
        }

        if (done.Count > 0) _configService.Save();

        void DropIfUnpausedByHand(string key)
        {
            var parts = key.Split('|', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out var serverIndex)) return;
            var pair = _pairManager.GetPairByUID(serverIndex, parts[1]);
            if (pair == null)
            {
                if (PairGone(key, serverIndex)) done.Add(key);
                return;
            }
            _missingSince.Remove(key);
            if (pair.IsPaused) _seenPaused.Add(key);
            else if (_seenPaused.Contains(key))
            {
                Logger.LogDebug("Timed pause for {uid} on server {server} dropped: unpaused by hand", parts[1], serverIndex);
                done.Add(key);
            }
        }
    }

    // Unpaired or left the syncshell: the entry would wait forever. Missing for 5+ min while the server has other pairs online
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
        Logger.LogDebug("Timed pause {key} dropped: no such pair on server {server}", key, serverIndex);
        return true;
    }
}
