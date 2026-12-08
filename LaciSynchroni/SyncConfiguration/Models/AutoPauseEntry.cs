using System.Text.Json.Serialization;

namespace LaciSynchroni.SyncConfiguration.Models;

public enum AutoPauseReason
{
    Vram,
    Triangles,
    Height,
    // paused by the dynamic limits (FPS target / max modded players)
    Dynamic,
}

/// <summary>
/// One automatic pause and everything measured at that moment, so a later settings change can decide whether it still applies.
/// A stat that wasn't measured is null (e.g. triangles when VRAM paused before the download).
/// </summary>
public class AutoPauseEntry
{
    public int ServerIndex { get; set; }
    public string Uid { get; set; } = string.Empty;
    public string PlayerName { get; set; } = string.Empty;
    // name+world hash: finds the character nearby while paused (a paused pair has no handler)
    public string Ident { get; set; } = string.Empty;
    public AutoPauseReason Reason { get; set; }
    public DateTime PausedAtUtc { get; set; }
    public long? VramBytes { get; set; }
    public long? Triangles { get; set; }
    public float? HeightCm { get; set; }
    public float? HeightPercent { get; set; }
    // seen paused at least once; a later unpause we didn't send was done by hand
    public bool Confirmed { get; set; }

    [JsonIgnore] public bool Nearby { get; set; }
    [JsonIgnore] public bool RecheckWhenConnected { get; set; }
}
