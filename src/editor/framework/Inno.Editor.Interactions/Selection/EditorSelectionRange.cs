using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes a range in the explicit ordered targets supplied to editor/select-range.
/// </summary>
/// <remarks>
/// Capture selectionVersion from IEditorQueries.GetSelection. Targets identify the visible order;
/// endpointIndex and anchorIndex refer to that order. Execution rejects a stale selection revision.
/// The request and result retain no view, object instance or plugin callback.
/// </remarks>
[GenerateSerializationConverter]
public sealed class EditorSelectionRange : ISerializable
{
    /// <summary>
    /// Gets or sets the clicked endpoint index, which becomes the primary selection.
    /// </summary>
    [SerializableProperty]
    public int endpointIndex { get; set; }

    /// <summary>
    /// Gets or sets the explicit range anchor index; use the endpoint when the old anchor is not visible.
    /// </summary>
    [SerializableProperty]
    public int anchorIndex { get; set; }

    /// <summary>
    /// Gets or sets whether current members outside the range remain selected.
    /// </summary>
    [SerializableProperty]
    public bool additive { get; set; }

    /// <summary>
    /// Gets or sets the selection revision on which anchor and additive membership were based.
    /// </summary>
    [SerializableProperty]
    public ulong selectionVersion { get; set; }
}
