namespace Inno.Editor.Interactions;

/// <summary>
/// Names the event families recorded by the built-in Editor features.
/// </summary>
public static class EditorEventKinds
{
    /// <summary>
    /// An action completed through any client, panel, menu or shortcut.
    /// </summary>
    public const string C_ACTION = "action";

    /// <summary>
    /// The Play Mode lifecycle changed state.
    /// </summary>
    public const string C_PLAY_MODE = "play-mode";
}
