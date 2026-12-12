namespace Inno.Editor.Interactions;

/// <summary>
/// Optionally declares which active scene content a registered mode is suited to edit.
/// </summary>
public interface IEditorSceneModeAffinity
{
    /// <summary>
    /// Scores the active scene without editing it or opening a viewport session.
    /// </summary>
    /// <param name="context">
    /// A component query valid only during this call.
    /// </param>
    /// <returns>
    /// A positive score for compatible content, or zero to defer to the project default. Equal
    /// positive scores are resolved by the normal registration order.
    /// </returns>
    int Rate(EditorSceneModeAffinityContext context);
}
