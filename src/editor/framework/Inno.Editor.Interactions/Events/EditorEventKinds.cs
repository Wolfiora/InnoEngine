namespace Inno.Editor.Interactions;

/// <summary>
/// Names the event families recorded by the built-in Editor features.
/// </summary>
public sealed class EditorEventKinds
{
    /// <summary>
    /// An action completed through any client, panel, menu or shortcut.
    /// </summary>
    public const string ACTION = "action";

    /// <summary>
    /// The Play Mode lifecycle changed state.
    /// </summary>
    public const string PLAY_MODE = "play-mode";

    private EditorEventKinds() {}
}
