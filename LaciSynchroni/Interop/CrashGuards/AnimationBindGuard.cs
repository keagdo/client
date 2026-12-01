// Adapted from PlayerSync (MIT License, Copyright (c) 2022 Penumbra-Sync):
// https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync/Interop/AnimationBindGuard.cs

using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility.Signatures;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.Interop.CrashGuards;

/// <summary>
/// When an animation clip is evaluated while a character's skeleton is mid-rebuild during a
/// redraw, its bone mapper is briefly null and the game crashes. This hooks the crashing function,
/// which takes the mapper as its first argument, and returns 0 when it's null. The caller already
/// treats 0 as "no result" and bails out cleanly: one animation frame is dropped instead of a crash.
/// </summary>
/// <remarks>
/// In a busy modded-emote venue a single redraw of a paired character can hit this, and a venue-wide
/// redraw (e.g. a DJ track change) can crash many clients at once. The function unconditionally
/// dereferences [arg1+8], so a null arg1 is always a would-crash; there is no legitimate null path.
/// </remarks>
public sealed class AnimationBindGuard : IHostedService, IDisposable
{
    private delegate nint AnimationBindDelegate(nint arg1, nint arg2, nint arg3, nint arg4);

    private readonly ILogger<AnimationBindGuard> _logger;
    private readonly CrashGuardNotifier _notifier;

    // Up to `mov rbp, rcx`; unique single match in ffxiv_dx11.exe.
    [Signature("48 89 5C 24 18 48 89 6C 24 20 41 54 41 56 41 57 48 83 EC 30 48 8B E9", DetourName = nameof(Detour))]
    private readonly Hook<AnimationBindDelegate>? _hook;

    private long _caughtCount;
    private long _lastLogTickMs;

    public AnimationBindGuard(ILogger<AnimationBindGuard> logger, IGameInteropProvider gameInterop, CrashGuardNotifier notifier)
    {
        _logger = logger;
        _notifier = notifier;
        try
        {
            gameInterop.InitializeFromAttributes(this);
            _logger.LogInformation("AnimationBindGuard: hook resolved at 0x{Address:X}.", _hook!.Address);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AnimationBindGuard: signature did not resolve (game patch?); this crash guard is INACTIVE.");
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _hook?.Enable();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _hook?.Disable();
        return Task.CompletedTask;
    }

    public void Dispose() => _hook?.Dispose();

    // Runs on the game's framework thread (animation tick), a hot path: keep it minimal.
    private nint Detour(nint arg1, nint arg2, nint arg3, nint arg4)
    {
        if (arg1 == nint.Zero)
        {
            _caughtCount++;
            var now = Environment.TickCount64;
            if (now - _lastLogTickMs > 5000)
            {
                _lastLogTickMs = now;
                _logger.LogWarning("AnimationBindGuard: skipped a null skeleton-mapper bind that would have crashed Havok (total caught: {Count}).", _caughtCount);
            }
            _notifier.Blocked("an animation on a character that was being redrawn");
            return nint.Zero;
        }

        return _hook!.Original(arg1, arg2, arg3, arg4);
    }
}
