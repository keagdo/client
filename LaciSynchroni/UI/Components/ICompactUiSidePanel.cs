using System.Numerics;

namespace LaciSynchroni.UI.Components;

/// <summary>
/// A panel attached to the main window's right edge, like the service connections panel: it moves with the main window
/// and is only drawn while the main window is open. Register implementations in DI; open ones are drawn left to right.
/// </summary>
public interface ICompactUiSidePanel
{
    /// <summary>Whether the panel is drawn. The main window sets it to false when the panel is closed.</summary>
    bool IsOpen { get; set; }

    /// <summary>Unique ImGui window id.</summary>
    string WindowId { get; }

    /// <summary>Size the first time the panel is shown; the user can resize it after that.</summary>
    Vector2 DefaultSize { get; }

    /// <summary>Draws the content, inside the panel's window.</summary>
    void Draw();
}
