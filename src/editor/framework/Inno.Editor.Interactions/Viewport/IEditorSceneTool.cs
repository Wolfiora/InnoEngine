namespace Inno.Editor.Interactions;

/// <summary>
/// Supplies an optional editing tool for a Scene mode.
/// </summary>
public interface IEditorSceneTool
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
    IEditorSceneToolSession Open(EditorSceneToolContext context);
}
