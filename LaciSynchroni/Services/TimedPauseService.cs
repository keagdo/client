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
                if (until > now) continue;
                var parts = key.Split('|', 2);
                if (parts.Length != 2 || !int.TryParse(parts[0], out var serverIndex))
                {
                    done.Add(key);
                    continue;
                }

                var pair = _pairManager.GetPairByUID(serverIndex, parts[1]);
                if (pair == null) continue; // not connected yet, try again later
                if (pair.IsPaused)
                {
                    Logger.LogInformation("Timed pause for {uid} on server {server} ran out, unpausing", parts[1], serverIndex);
                    // ours, not a manual unpause: no grace period
                    lock (_configService.Current.AutoPauses) _configService.Current.AutoPauses.Remove(key);
                    Mediator.Publish(new UnpauseMessage(serverIndex, pair.UserData));
                }
                done.Add(key);
            }

            done.ForEach(k => pauses.Remove(k));
        }

        if (done.Count > 0) _configService.Save();
    }
}
