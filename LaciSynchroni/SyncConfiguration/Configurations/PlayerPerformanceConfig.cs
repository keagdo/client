using LaciSynchroni.SyncConfiguration.Models;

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
    // keep players over the limits vanilla instead of pausing them on the server
    public bool FilterInsteadOfPausing { get; set; } = false;
    public bool NotifyOnAutoPause { get; set; } = true;
    public int VRAMSizeAutoPauseThresholdMiB { get; set; } = 550;
    public int TrisAutoPauseThresholdThousands { get; set; } = 250;
    public bool HeightThresholdUseFixedHeight { get; set; } = false;
    public int HeightAutoPauseThresholdPercent { get; set; } = 200;
    public int HeightThresholdFixedCm { get; set; } = 350;
    public int HeightWarningThresholdPercent { get; set; } = 150;
    public int HeightWarningFixedCm { get; set; } = 275;
    public bool HeightThresholdShowFeet { get; set; } = false;
    // "serverIndex|UID" -> when to unpause (UTC)
    public Dictionary<string, DateTime> TimedPauses { get; set; } = new(StringComparer.Ordinal);
    public List<string> UIDsToIgnore { get; set; } = new();
    // 0 = paused until unpaused by hand
    public int ThresholdAutoPauseMinutes { get; set; } = 0;
    public int AllowForMinutes { get; set; } = 30;
    // 0 = off
    public int AutoPauseGraceMinutes { get; set; } = 0;
    // "serverIndex|UID" -> the automatic pause currently in effect
    public Dictionary<string, AutoPauseEntry> AutoPauses { get; set; } = new(StringComparer.Ordinal);
    // "serverIndex|UID" -> no automatic pause until (UTC); set by "Allow for" and the grace period
    public Dictionary<string, DateTime> AutoPauseExemptUntil { get; set; } = new(StringComparer.Ordinal);

    // dynamic limits: filter/pause players while the FPS is below a target or more than N players are modded
    public bool DynamicLimitsEnabled { get; set; } = false;
    public bool DynamicFpsEnabled { get; set; } = true;
    public int DynamicFpsTarget { get; set; } = 50;
    public int DynamicFpsHeadroom { get; set; } = 10;
    public bool DynamicMaxModdedEnabled { get; set; } = false;
    public int DynamicMaxModded { get; set; } = 20;
    public DynamicLimitOrder DynamicOrder { get; set; } = DynamicLimitOrder.CameraDistance;
    public int DynamicCheckSeconds { get; set; } = 5;
    public int DynamicMinSwitchSeconds { get; set; } = 30;
    public int DynamicSwapMarginPercent { get; set; } = 25;
    public bool DynamicExemptWhitelist { get; set; } = true;
    public bool DynamicExemptPreferred { get; set; } = true;
    public bool DynamicExemptParty { get; set; } = true;
    public bool DynamicExemptFriends { get; set; } = false;

    public bool ShowPlayerPerformanceInMainUi { get; set; } = true;
}