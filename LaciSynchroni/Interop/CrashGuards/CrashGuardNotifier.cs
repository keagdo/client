using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration.Models;

namespace LaciSynchroni.Interop.CrashGuards;

/// <summary>
/// Tells the user when a crash guard blocked something. Each guard writes its own detailed
/// (rate-limited) log entry; this only adds the on-screen notification.
/// </summary>
public sealed class CrashGuardNotifier(SyncMediator mediator)
{
    // A busy venue can trigger a guard many times per frame, so notify at most this often.
    private static readonly TimeSpan NotificationInterval = TimeSpan.FromMinutes(10);
    private long _nextNotificationTicks;

    /// <summary>Safe to call from a hook detour: it only enqueues a mediator message.</summary>
    public void Blocked(string what)
    {
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextNotificationTicks);
        if (now < next || Interlocked.CompareExchange(ref _nextNotificationTicks, now + (long)NotificationInterval.TotalMilliseconds, next) != next)
            return;

        mediator.Publish(new NotificationMessage("Crash prevented",
            $"Laci blocked {what} that could have crashed your game, most likely from a pair's modded animation. "
            + "That animation may not play. Details are in /xllog.",
            NotificationType.Warning, TimeSpan.FromSeconds(10)));
    }
}
