namespace LaciSynchroni.SyncConfiguration.Models;

/// <summary>Who the dynamic limits take out first.</summary>
public enum DynamicLimitOrder
{
    CameraDistance,
    Vram,
    Triangles,
    // distance from the camera x VRAM: big and far away goes first, small and close stays
    Combined,
}
