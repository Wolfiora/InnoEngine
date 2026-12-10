namespace Inno.Editor.Interactions;

/// <summary>
/// Provides a tool with the shared viewport identity, selection and reversible edits.
/// </summary>
public sealed class EditorSceneToolContext
{
    internal EditorSceneToolContext(EditorSceneModeContext viewport)
    {
        this.viewport = viewport;
    }

    /// <summary>
    /// Gets the current viewport's shared services.
    /// </summary>
    public EditorSceneModeContext viewport { get; }
}
