namespace Inno.Editor.Rendering;

/// <summary>
/// Identifies the rendering Pipeline feature's presentation-independent editing actions.
/// </summary>
public static class PipelineActionIDs
{
    /// <summary>
    /// Applies explicit Pipeline source candidates through shared history without changing the active renderer.
    /// </summary>
    public const string C_EDIT_DRAFT = "pipeline/edit-draft";
}
