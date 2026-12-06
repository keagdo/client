using Dalamud.Interface;
using System.Numerics;

namespace LaciSynchroni.UI.Components;

/// <summary>
/// An icon button in the main window's header row, drawn left of the service connections button.
/// Register implementations in DI; the main window draws every one that is shown, right to left in registration order.
/// </summary>
public interface ICompactUiHeaderButton
{
    /// <summary>Whether the button is drawn this frame.</summary>
    bool IsShown { get; }

    FontAwesomeIcon Icon { get; }

    /// <summary>Icon colour, or null for the default.</summary>
    Vector4? Color { get; }

    string Tooltip { get; }

    void OnClick();

    /// <summary>Called on a right-click. Does nothing unless the button needs it.</summary>
    void OnRightClick() { }
}
