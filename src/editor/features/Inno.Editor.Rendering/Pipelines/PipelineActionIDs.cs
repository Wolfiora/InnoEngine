namespace Inno.Editor.Rendering;

/// <summary>
/// Identifies the rendering Pipeline feature's presentation-independent editing actions.
/// </summary>
public sealed class PipelineActionIDs
{
    /// <summary>
    /// Applies explicit Pipeline source candidates through shared history without changing the active renderer.
    /// </summary>
    public const string EDIT_DRAFT = "pipeline/edit-draft";

    private PipelineActionIDs() {}
}
