namespace Inno.UI;

/// <summary>
/// Optional on-demand inspection of a retained UI without consuming input or advancing layout.
/// </summary>
public interface IUIInspection
{
    /// <summary>
    /// Reads document elements in stable tree order for the current frame.
    /// </summary>
    /// <param name="offset">
    /// Number of elements to skip.
    /// </param>
    /// <param name="count">
    /// Maximum number of elements to return, from one through 1000.
    /// </param>
    /// <returns>
    /// Detached element data, or null when this backend cannot inspect the requested page.
    /// </returns>
    UIElementSnapshot[]? ReadElements(
        int offset,
        int count
    );
}

/// <summary>
/// One element in the current layout. Indices are meaningful only within the captured frame.
/// </summary>
/// <param name="contextID">
/// Backend context identity within this session.
/// </param>
/// <param name="documentID">
/// Retained document identity.
/// </param>
/// <param name="index">
/// Zero-based traversal index across all documents.
/// </param>
/// <param name="parent">
/// Parent traversal index or minus one for a document root.
/// </param>
/// <param name="viewportWidth">
/// Context width in pixels.
/// </param>
/// <param name="viewportHeight">
/// Context height in pixels.
/// </param>
/// <param name="id">
/// Document element identifier, if present.
/// </param>
/// <param name="tag">
/// Element tag.
/// </param>
/// <param name="text">
/// Direct child text in document order.
/// </param>
/// <param name="left">
/// Left edge in context pixels.
/// </param>
/// <param name="top">
/// Top edge in context pixels.
/// </param>
/// <param name="width">
/// Layout width in pixels.
/// </param>
/// <param name="height">
/// Layout height in pixels.
/// </param>
/// <param name="visible">
/// Visibility including ancestors.
/// </param>
/// <param name="enabled">
/// Whether the element and its ancestors allow interaction.
/// </param>
public sealed record UIElementSnapshot(
    ulong contextID,
    ulong documentID,
    int index,
    int parent,
    int viewportWidth,
    int viewportHeight,
    string id,
    string tag,
    string text,
    float left,
    float top,
    float width,
    float height,
    bool visible,
    bool enabled
) {
    /// <summary>
    /// Gets the current non-password form value.
    /// </summary>
    public string value { get; init; } = string.Empty;

    /// <summary>
    /// Gets whether the document currently focuses this element.
    /// </summary>
    public bool focused { get; init; }

    /// <summary>
    /// Gets whether this element or a descendant receives a center hit within its own context.
    /// </summary>
    public bool hit { get; init; }

    /// <summary>
    /// Gets the projected horizontal position in game output pixels when the center receives pointer input.
    /// </summary>
    public float? inputX { get; init; }

    /// <summary>
    /// Gets the projected vertical position in game output pixels when the center receives pointer input.
    /// </summary>
    public float? inputY { get; init; }

    /// <summary>
    /// Gets the session layout revision. Restart paging if it changes.
    /// </summary>
    public long revision { get; init; }
}
