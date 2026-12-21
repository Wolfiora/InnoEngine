using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Scripting;

internal sealed class SourcePosition : ISerializable
{
    /// <summary>
    /// Open C# document identified by editor/documents.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; }

    /// <summary>
    /// The exact open draft revision to read.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Zero-based UTF-16 offset in the current draft.
    /// </summary>
    [SerializableProperty]
    public int offset { get; set; }
}
