using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Interactions;

/// <summary>
/// Carries a complete text replacement and its expected document revision.
/// </summary>
public struct EditorTextAssignment : ISerializable
{
    /// <summary>
    /// Gets or sets the open document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; }

    /// <summary>
    /// Gets or sets the revision from documents/text.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets the new unsaved text.
    /// </summary>
    [SerializableProperty]
    public string text { get; set; }
}
