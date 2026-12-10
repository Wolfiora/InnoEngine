namespace Inno.Editor.Interactions;

/// <summary>
/// Supplies an editing model for a Scene viewport.
/// </summary>
public interface IEditorSceneMode
{
    /// <summary>
    /// Opens a session with state isolated to one viewport.
    /// </summary>
    /// <param name="context">
    /// The services scoped to the viewport session.
    /// </param>
    /// <returns>
    /// The new session, owned and retired by the viewport host.
    /// </returns>
    IEditorSceneModeSession Open(EditorSceneModeContext context);
}
