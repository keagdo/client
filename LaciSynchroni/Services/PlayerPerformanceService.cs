using System.Collections.Concurrent;
using LaciSynchroni.Common.Data;
using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.FileCache;
using LaciSynchroni.Interop;
using LaciSynchroni.PlayerData.Handlers;
using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services.Events;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration;
using LaciSynchroni.SyncConfiguration.Models;
using LaciSynchroni.UI;
using LaciSynchroni.WebAPI.Files.Models;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.Services;

public class PlayerPerformanceService
{
    private readonly FileCacheManager _fileCacheManager;
    private readonly XivDataAnalyzer _xivDataAnalyzer;
    private readonly ILogger<PlayerPerformanceService> _logger;
    private readonly SyncMediator _mediator;
    private readonly PlayerPerformanceConfigService _playerPerformanceConfigService;
    private readonly Dictionary<string, bool> _warnedForPlayers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _warnedForHeight = new(StringComparer.Ordinal);

    public PlayerPerformanceService(ILogger<PlayerPerformanceService> logger, SyncMediator mediator,
        PlayerPerformanceConfigService playerPerformanceConfigService, FileCacheManager fileCacheManager,
        XivDataAnalyzer xivDataAnalyzer)
    {
        _logger = logger;
        _mediator = mediator;
        _playerPerformanceConfigService = playerPerformanceConfigService;
        _fileCacheManager = fileCacheManager;
        _xivDataAnalyzer = xivDataAnalyzer;
    }

    public async Task<bool> CheckBothThresholds(PairHandler pairHandler, CharacterData charaData)
    {
        var config = _playerPerformanceConfigService.Current;
        bool notPausedAfterVram = ComputeAndAutoPauseOnVRAMUsageThresholds(pairHandler, charaData, []);
        if (!notPausedAfterVram) return false;
        bool notPausedAfterTris = await CheckTriangleUsageThresholds(pairHandler, charaData).ConfigureAwait(false);
        if (!notPausedAfterTris) return false;

        if (config.UIDsToIgnore
            .Exists(uid => string.Equals(uid, pairHandler.Pair.UserData.Alias, StringComparison.Ordinal) || string.Equals(uid, pairHandler.Pair.UserData.UID, StringComparison.Ordinal)))
            return true;


        var vramUsage = pairHandler.Pair.LastAppliedApproximateVRAMBytes;
        var triUsage = pairHandler.Pair.LastAppliedDataTris;

        bool isPrefPerm = pairHandler.Pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky);

        bool exceedsTris = CheckForThreshold(config.WarnOnExceedingThresholds, config.TrisWarningThresholdThousands * 1000,
            triUsage, config.WarnOnPreferredPermissionsExceedingThresholds, isPrefPerm);
        bool exceedsVram = CheckForThreshold(config.WarnOnExceedingThresholds, config.VRAMSizeWarningThresholdMiB * 1024 * 1024,
            vramUsage, config.WarnOnPreferredPermissionsExceedingThresholds, isPrefPerm);

        if (_warnedForPlayers.TryGetValue(pairHandler.Pair.UserData.UID, out bool hadWarning) && hadWarning)
        {
            _warnedForPlayers[pairHandler.Pair.UserData.UID] = exceedsTris || exceedsVram;
            return true;
        }

        _warnedForPlayers[pairHandler.Pair.UserData.UID] = exceedsTris || exceedsVram;

        if (exceedsVram)
        {
            _mediator.Publish(new EventMessage(new Event(pairHandler.Pair.PlayerName, pairHandler.Pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
                $"Exceeds VRAM threshold: ({UiSharedService.ByteToString(vramUsage, addSuffix: true)}/{config.VRAMSizeWarningThresholdMiB} MiB)")));
        }

        if (exceedsTris)
        {
            _mediator.Publish(new EventMessage(new Event(pairHandler.Pair.PlayerName, pairHandler.Pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
                $"Exceeds triangle threshold: ({triUsage}/{config.TrisAutoPauseThresholdThousands * 1000} triangles)")));
        }

        if (exceedsTris || exceedsVram)
        {
            string warningText = string.Empty;
            if (exceedsTris && !exceedsVram)
            {
                warningText = $"Player {pairHandler.Pair.PlayerName} ({pairHandler.Pair.UserData.AliasOrUID}) exceeds your configured triangle warning threshold (" +
                    $"{triUsage}/{config.TrisWarningThresholdThousands * 1000} triangles).";
            }
            else if (!exceedsTris)
            {
                warningText = $"Player {pairHandler.Pair.PlayerName} ({pairHandler.Pair.UserData.AliasOrUID}) exceeds your configured VRAM warning threshold (" +
                    $"{UiSharedService.ByteToString(vramUsage, true)}/{config.VRAMSizeWarningThresholdMiB} MiB).";
            }
            else
            {
                warningText = $"Player {pairHandler.Pair.PlayerName} ({pairHandler.Pair.UserData.AliasOrUID}) exceeds both VRAM warning threshold (" +
                    $"{UiSharedService.ByteToString(vramUsage, true)}/{config.VRAMSizeWarningThresholdMiB} MiB) and " +
                    $"triangle warning threshold ({triUsage}/{config.TrisWarningThresholdThousands * 1000} triangles).";
            }

            _mediator.Publish(new NotificationMessage($"{pairHandler.Pair.PlayerName} ({pairHandler.Pair.UserData.AliasOrUID}) exceeds performance threshold(s)",
                warningText, NotificationType.Warning));
        }

        return true;
    }

    public async Task<bool> CheckTriangleUsageThresholds(PairHandler pairHandler, CharacterData charaData)
    {
        var config = _playerPerformanceConfigService.Current;
        var pair = pairHandler.Pair;

        long triUsage = 0;

        if (!charaData.FileReplacements.TryGetValue(ObjectKind.Player, out List<FileReplacementData>? playerReplacements))
        {
            pair.LastAppliedDataTris = 0;
            return true;
        }

        var moddedModelHashes = playerReplacements.Where(p => string.IsNullOrEmpty(p.FileSwapPath) && p.GamePaths.Any(g => g.EndsWith("mdl", StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Hash)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var hash in moddedModelHashes)
        {
            triUsage += await _xivDataAnalyzer.GetTrianglesByHash(hash).ConfigureAwait(false);
        }

        pair.LastAppliedDataTris = triUsage;

        _logger.LogDebug("Calculated VRAM usage for {p}", pairHandler);

        // no warning of any kind on ignored pairs
        if (config.UIDsToIgnore
            .Exists(uid => string.Equals(uid, pair.UserData.Alias, StringComparison.Ordinal) || string.Equals(uid, pair.UserData.UID, StringComparison.Ordinal)))
            return true;
        if (IsExempt(pair)) return true;

        bool isPrefPerm = pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky);

        // now check auto pause
        if (CheckForThreshold(config.AutoPausePlayersExceedingThresholds, config.TrisAutoPauseThresholdThousands * 1000,
            triUsage, config.AutoPausePlayersWithPreferredPermissionsExceedingThresholds, isPrefPerm))
        {
            if (!AlreadyFiltered(pairHandler))
            _mediator.Publish(new NotificationMessage($"{pair.PlayerName} ({pair.UserData.AliasOrUID}) {Paused}",
                $"Player {pair.PlayerName} ({pair.UserData.AliasOrUID}) exceeded your configured triangle auto pause threshold (" +
                $"{triUsage}/{config.TrisAutoPauseThresholdThousands * 1000} triangles)" +
                $" and has been {Paused}.",
                NotificationType.Warning));

            _mediator.Publish(new EventMessage(new Event(pair.PlayerName, pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
                $"Exceeds triangle threshold: {Paused} ({triUsage}/{config.TrisAutoPauseThresholdThousands * 1000} triangles)")));

            AutoPause(pairHandler, charaData, AutoPauseReason.Triangles, config.ThresholdAutoPauseMinutes, pair.LastAppliedApproximateVRAMBytes, triUsage);

            return false;
        }

        return true;
    }

    public bool ComputeAndAutoPauseOnVRAMUsageThresholds(PairHandler pairHandler, CharacterData charaData, List<DownloadFileTransfer> toDownloadFiles)
    {
        var config = _playerPerformanceConfigService.Current;
        var pair = pairHandler.Pair;

        long vramUsage = 0;

        if (!charaData.FileReplacements.TryGetValue(ObjectKind.Player, out List<FileReplacementData>? playerReplacements))
        {
            pair.LastAppliedApproximateVRAMBytes = 0;
            return true;
        }

        var moddedTextureHashes = playerReplacements.Where(p => string.IsNullOrEmpty(p.FileSwapPath) && p.GamePaths.Any(g => g.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Hash)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var hash in moddedTextureHashes)
        {
            long fileSize = 0;

            var download = toDownloadFiles.Find(f => string.Equals(hash, f.Hash, StringComparison.OrdinalIgnoreCase));
            if (download != null)
            {
                fileSize = download.TotalRaw;
            }
            else
            {
                var fileEntry = _fileCacheManager.GetFileCacheByHash(hash);
                if (fileEntry == null) continue;

                if (fileEntry.Size == null)
                {
                    fileEntry.Size = new FileInfo(fileEntry.ResolvedFilepath).Length;
                    _fileCacheManager.UpdateHashedFile(fileEntry, computeProperties: true);
                }

                fileSize = fileEntry.Size.Value;
            }

            vramUsage += fileSize;
        }

        pair.LastAppliedApproximateVRAMBytes = vramUsage;

        _logger.LogDebug("Calculated VRAM usage for {p}", pairHandler);

        // no warning of any kind on ignored pairs
        if (config.UIDsToIgnore
            .Exists(uid => string.Equals(uid, pair.UserData.Alias, StringComparison.Ordinal) || string.Equals(uid, pair.UserData.UID, StringComparison.Ordinal)))
            return true;
        if (IsExempt(pair)) return true;

        bool isPrefPerm = pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky);

        // now check auto pause
        if (CheckForThreshold(config.AutoPausePlayersExceedingThresholds, config.VRAMSizeAutoPauseThresholdMiB * 1024 * 1024,
            vramUsage, config.AutoPausePlayersWithPreferredPermissionsExceedingThresholds, isPrefPerm))
        {
            if (!AlreadyFiltered(pairHandler))
            _mediator.Publish(new NotificationMessage($"{pair.PlayerName} ({pair.UserData.AliasOrUID}) {Paused}",
                $"Player {pair.PlayerName} ({pair.UserData.AliasOrUID}) exceeded your configured VRAM auto pause threshold (" +
                $"{UiSharedService.ByteToString(vramUsage, addSuffix: true)}/{config.VRAMSizeAutoPauseThresholdMiB}MiB)" +
                $" and has been {Paused}.",
                NotificationType.Warning));

            AutoPause(pairHandler, charaData, AutoPauseReason.Vram, config.ThresholdAutoPauseMinutes, vramUsage, null);

            _mediator.Publish(new EventMessage(new Event(pair.PlayerName, pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
                $"Exceeds VRAM threshold: {Paused} ({UiSharedService.ByteToString(vramUsage, addSuffix: true)}/{config.VRAMSizeAutoPauseThresholdMiB} MiB)")));

            return false;
        }

        return true;
    }

    /// <summary>
    /// Height check, run before downloads. Warns about and/or pauses a pair taller than the configured threshold.
    /// Returns false when the pair was paused.
    /// </summary>
    public bool CheckHeightAutoPauseThreshold(PairHandler pairHandler, CharacterData charaData)
    {
        var config = _playerPerformanceConfigService.Current;
        if (!config.AutoPausePlayersExceedingThresholds && !config.WarnOnExceedingThresholds) return true;

        var pair = pairHandler.Pair;
        bool IsListed(List<string> list) => list.Exists(uid => string.Equals(uid, pair.UserData.Alias, StringComparison.Ordinal)
            || string.Equals(uid, pair.UserData.UID, StringComparison.Ordinal));
        if (IsListed(config.UIDsToIgnore) || IsExempt(pair)) return true;

        var height = MeasureHeight(charaData);
        if (height == null)
        {
            _logger.LogDebug("Could not determine height for {p}, skipping height check", pairHandler);
            return true;
        }

        var h = height;
        bool useFixed = config.HeightThresholdUseFixedHeight;
        bool Exceeds(int percent, int cm) => useFixed ? h.Cm > cm : h.PercentOfVanillaMax > percent;
        string Details(int percent, int cm) => $"{CharacterHeight.Format(h.Cm, config.HeightThresholdShowFeet)} ({h.PercentOfVanillaMax:F0}%), threshold "
            + (useFixed ? CharacterHeight.Format(cm, config.HeightThresholdShowFeet) : $"{percent}% of max vanilla height");

        bool exceedsWarning = Exceeds(config.HeightWarningThresholdPercent, config.HeightWarningFixedCm);
        // warn once per player until they drop below the warning threshold again
        bool alreadyWarned = _warnedForHeight.TryGetValue(pair.UserData.UID, out var warned) && warned;
        _warnedForHeight[pair.UserData.UID] = exceedsWarning;

        bool isPrefPerm = pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky);
        if (!config.AutoPausePlayersExceedingThresholds
            || (isPrefPerm && !config.AutoPausePlayersWithPreferredPermissionsExceedingThresholds)
            || !Exceeds(config.HeightAutoPauseThresholdPercent, config.HeightThresholdFixedCm))
        {
            if (exceedsWarning && config.WarnOnExceedingThresholds && (!isPrefPerm || config.WarnOnPreferredPermissionsExceedingThresholds) && !alreadyWarned)
            {
                var warnDetails = Details(config.HeightWarningThresholdPercent, config.HeightWarningFixedCm);
                _mediator.Publish(new NotificationMessage($"{pair.PlayerName} ({pair.UserData.AliasOrUID}) exceeds height threshold",
                    $"Player {pair.PlayerName} ({pair.UserData.AliasOrUID}) is taller than your configured height warning threshold: {warnDetails}.",
                    NotificationType.Warning));
                _mediator.Publish(new EventMessage(new Event(pair.PlayerName, pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
                    $"Exceeds height warning threshold: {warnDetails}")));
            }
            return true;
        }

        string details = Details(config.HeightAutoPauseThresholdPercent, config.HeightThresholdFixedCm);

        int minutes = config.ThresholdAutoPauseMinutes;
        string durationText = config.FilterInsteadOfPausing ? string.Empty : minutes > 0 ? $" for {FormatMinutes(minutes)}" : " until you unpause them";
        if (config.NotifyOnAutoPause && !AlreadyFiltered(pairHandler))
            _mediator.Publish(new NotificationMessage($"{pair.PlayerName} ({pair.UserData.AliasOrUID}) {Paused}",
                $"Player {pair.PlayerName} ({pair.UserData.AliasOrUID}) is taller than your configured height auto pause threshold ({details}) " +
                $"and has been {Paused}{durationText}.",
                NotificationType.Warning));
        _mediator.Publish(new EventMessage(new Event(pair.PlayerName, pair.UserData, nameof(PlayerPerformanceService), EventSeverity.Warning,
            $"Exceeds height threshold: {Paused}{durationText} ({details})")));

        AutoPause(pairHandler, charaData, AutoPauseReason.Height, minutes, null, null);
        return false;
    }

    private bool HeightExceeds(float cm, float percentOfVanillaMax)
    {
        var config = _playerPerformanceConfigService.Current;
        return config.HeightThresholdUseFixedHeight
            ? cm > config.HeightThresholdFixedCm
            : percentOfVanillaMax > config.HeightAutoPauseThresholdPercent;
    }

    public bool IsExempt(Pair pair)
    {
        var config = _playerPerformanceConfigService.Current;
        lock (config.AutoPauseExemptUntil)
            return config.AutoPauseExemptUntil.TryGetValue(TimedPauseService.Key(pair.ServerIndex, pair.UserData.UID), out var until)
                && until > DateTime.UtcNow;
    }

    /// <summary>
    /// Pauses the pair and saves why, with every stat known for this data, so a settings change can undo it later.
    /// </summary>
    private void AutoPause(PairHandler pairHandler, CharacterData charaData, AutoPauseReason reason, int minutes, long? vramBytes, long? triangles)
    {
        var config = _playerPerformanceConfigService.Current;
        var pair = pairHandler.Pair;
        var key = TimedPauseService.Key(pair.ServerIndex, pair.UserData.UID);
        var height = MeasureHeight(charaData);
        var now = DateTime.UtcNow;
        var entry = new AutoPauseEntry
        {
            ServerIndex = pair.ServerIndex,
            Uid = pair.UserData.UID,
            PlayerName = pair.PlayerName ?? string.Empty,
            Ident = pair.Ident,
            Reason = reason,
            PausedAtUtc = now,
            VramBytes = vramBytes,
            Triangles = triangles,
            HeightCm = height?.Cm,
            HeightPercent = height?.PercentOfVanillaMax,
        };

        // filter mode: no server pause, the PairHandler keeps them vanilla and they stay synced both ways.
        // The entry lives on the handler only (shown in the Auto-Paused folder), not in the saved pauses.
        if (config.FilterInsteadOfPausing)
        {
            if (pairHandler.FilterInfo is { } previous) entry.PausedAtUtc = previous.PausedAtUtc; // still filtered: keep "since"
            pairHandler.FilterInfo = entry;
            return;
        }

        lock (config.AutoPauses) config.AutoPauses[key] = entry;
        if (minutes > 0)
        {
            lock (config.TimedPauses)
                config.TimedPauses[key] = now.AddMinutes(minutes);
        }
        _playerPerformanceConfigService.Save();
        _mediator.Publish(new PauseMessage(pair.ServerIndex, pair.UserData));
    }

    private static CharacterHeight.Measurement? MeasureHeight(CharacterData charaData)
    {
        charaData.GlamourerData.TryGetValue(ObjectKind.Player, out var glamourer);
        charaData.CustomizePlusData.TryGetValue(ObjectKind.Player, out var customizePlus);
        return CharacterHeight.Measure(glamourer ?? string.Empty, charaData.ManipulationData, customizePlus ?? string.Empty);
    }

    /// <summary>
    /// Whether a saved automatic pause still applies under the current settings. A stat that wasn't measured doesn't keep
    /// anyone paused: once unpaused, their data is checked again anyway.
    /// </summary>
    public bool StillExceeds(AutoPauseEntry entry, Pair pair)
    {
        // dynamic pauses are lifted by DynamicLimitService, not by threshold changes
        if (entry.Reason == AutoPauseReason.Dynamic) return true;
        var config = _playerPerformanceConfigService.Current;
        bool IsListed(List<string> list) => list.Exists(uid => string.Equals(uid, pair.UserData.Alias, StringComparison.Ordinal)
            || string.Equals(uid, pair.UserData.UID, StringComparison.Ordinal));
        if (IsListed(config.UIDsToIgnore)) return false;

        bool isPrefPerm = pair.UserPair.OwnPermissions.HasFlag(UserPermissions.Sticky);
        bool prefPermToo = config.AutoPausePlayersWithPreferredPermissionsExceedingThresholds;

        if (entry.VramBytes is long vram && CheckForThreshold(config.AutoPausePlayersExceedingThresholds,
                config.VRAMSizeAutoPauseThresholdMiB * 1024L * 1024L, vram, prefPermToo, isPrefPerm))
            return true;
        if (entry.Triangles is long tris && CheckForThreshold(config.AutoPausePlayersExceedingThresholds,
                config.TrisAutoPauseThresholdThousands * 1000L, tris, prefPermToo, isPrefPerm))
            return true;
        return entry.HeightCm is float cm && entry.HeightPercent is float percent
            && config.AutoPausePlayersExceedingThresholds
            && (!isPrefPerm || prefPermToo)
            && HeightExceeds(cm, percent);
    }

    public bool FilterInsteadOfPausing => _playerPerformanceConfigService.Current.FilterInsteadOfPausing;

    private string Paused => _playerPerformanceConfigService.Current.FilterInsteadOfPausing ? "filtered (kept vanilla)" : "automatically paused";

    // a filtered player keeps sending data: only announce the first time
    private bool AlreadyFiltered(PairHandler pairHandler) => _playerPerformanceConfigService.Current.FilterInsteadOfPausing && pairHandler.IsFiltered;

    public static string FormatMinutes(int minutes) => minutes % 60 == 0 ? $"{minutes / 60} hour(s)" : $"{minutes} minutes";

    private static bool CheckForThreshold(bool thresholdEnabled, long threshold, long value, bool checkForPrefPerm, bool isPrefPerm) =>
        thresholdEnabled && threshold > 0 && threshold < value && ((checkForPrefPerm && isPrefPerm) || !isPrefPerm);
}