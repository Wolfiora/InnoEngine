namespace Inno.Editor.Rendering;

/// <summary>
/// Describes an isolated viewport submission. A retained image without a matching view is display-only.
/// </summary>
/// <param name="view">
/// Picking and manipulation data for the exact requested frame, or null when stale.
/// </param>
/// <param name="image">
/// Current image or the last compatible image while the replacement is pending.
/// </param>
/// <param name="error">
/// A failure that prevents the requested frame from being presented.
/// </param>
public readonly record struct EditorDocumentRenderResult(
    EditorDocumentView? view,
    EditorViewportComposition? image,
    string? error
) {
    /// <summary>
    /// Gets the presentation status independently of device submission.
    /// </summary>
    public EditorDocumentRenderState state
        => (view, image, error) switch
        {
            (not null, not null, null) => EditorDocumentRenderState.Current,
            (_, not null, _) => EditorDocumentRenderState.Stale,
            (_, _, not null) => EditorDocumentRenderState.Unavailable,
            _ => EditorDocumentRenderState.Waiting
        };
}
