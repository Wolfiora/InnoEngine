namespace Inno.Editor.Rendering;

/// <summary>
/// Describes availability of an isolated document view.
/// </summary>
public enum EditorDocumentRenderState
{
    /// <summary>
    /// The first image is pending.
    /// </summary>
    Waiting,
    /// <summary>
    /// Image and interaction data match the current request.
    /// </summary>
    Current,
    /// <summary>
    /// A prior image can be displayed without any interaction data.
    /// </summary>
    Stale,
    /// <summary>
    /// A failure prevents presentation.
    /// </summary>
    Unavailable
}
