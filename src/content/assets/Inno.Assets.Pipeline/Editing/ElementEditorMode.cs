namespace Inno.Assets.Pipeline;

/// <summary>
/// Identifies the scene presented to an element property editor.
/// </summary>
public enum ElementEditorMode
{
    /// <summary>
    /// The editable scene document.
    /// </summary>
    Edit,
    /// <summary>
    /// The running simulation.
    /// </summary>
    Play,
    /// <summary>
    /// The paused simulation.
    /// </summary>
    Pause
}
