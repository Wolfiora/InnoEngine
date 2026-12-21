using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

/// <summary>
/// Replaces one or more open text drafts of the same provider in one history entry.
/// </summary>
public sealed class EditorTextBatch : ISerializable
{
    /// <summary>
    /// Gets or sets the documents to replace.
    /// </summary>
    [SerializableProperty]
    public EditorTextAssignment[] entries { get; set; } = [];
}
