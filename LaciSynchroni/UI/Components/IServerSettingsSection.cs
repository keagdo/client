namespace LaciSynchroni.UI.Components;

/// <summary>
/// Extra, service-specific settings for one server, drawn as its own tab in the server's settings
/// (Settings > Service Settings). Register implementations in DI; the settings window draws every one that is shown.
/// </summary>
public interface IServerSettingsSection
{
    /// <summary>The tab's title.</summary>
    string Title { get; }

    /// <summary>Whether the tab is shown for this server.</summary>
    bool IsShownFor(int serverIndex);

    /// <summary>Draws the tab's content. Called every frame while the tab is open.</summary>
    void Draw(int serverIndex);
}
