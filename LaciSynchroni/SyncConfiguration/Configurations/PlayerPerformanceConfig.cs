namespace LaciSynchroni.SyncConfiguration.Configurations;

public class PlayerPerformanceConfig : ISyncConfiguration
{
    public int Version { get; set; } = 1;
    public bool ShowPerformanceIndicator { get; set; } = true;
    public bool WarnOnExceedingThresholds { get; set; } = true;
    public bool WarnOnPreferredPermissionsExceedingThresholds { get; set; } = false;
    public int VRAMSizeWarningThresholdMiB { get; set; } = 375;
    public int TrisWarningThresholdThousands { get; set; } = 165;
    public bool AutoPausePlayersExceedingThresholds { get; set; } = false;
    public bool AutoPausePlayersWithPreferredPermissionsExceedingThresholds { get; set; } = false;
    public bool NotifyOnAutoPause { get; set; } = true;
    public int VRAMSizeAutoPauseThresholdMiB { get; set; } = 550;
    public int TrisAutoPauseThresholdThousands { get; set; } = 250;
    public bool AutoPausePlayersExceedingHeightThreshold { get; set; } = false;
    public bool WarnOnExceedingHeightThreshold { get; set; } = false;
    public bool HeightThresholdUseFixedHeight { get; set; } = false;
    public int HeightAutoPauseThresholdPercent { get; set; } = 200;
    public int HeightThresholdFixedCm { get; set; } = 350;
    public bool HeightThresholdShowFeet { get; set; } = false;
    // 0 = paused until unpaused by hand
    public int HeightAutoPauseMinutes { get; set; } = 0;
    public List<string> UIDsToIgnoreForHeight { get; set; } = new();
    // "serverIndex|UID" -> when to unpause (UTC)
    public Dictionary<string, DateTime> TimedPauses { get; set; } = new(StringComparer.Ordinal);
    public List<string> UIDsToIgnore { get; set; } = new();

    public bool ShowPlayerPerformanceInMainUi { get; set; } = true;
}