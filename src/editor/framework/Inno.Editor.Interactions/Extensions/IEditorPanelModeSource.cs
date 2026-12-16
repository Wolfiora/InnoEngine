namespace Inno.Editor.Interactions;

/// <summary>
/// Reports the current world presentation mode from the built-in Editor mode owner.
/// </summary>
public interface IEditorPanelModeSource
{
    /// <summary>
    /// Gets the single currently presented mode, independent of whether simulation is paused.
    /// </summary>
    EditorPanelModes panelMode { get; }
}
