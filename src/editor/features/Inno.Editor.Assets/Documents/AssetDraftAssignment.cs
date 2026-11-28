using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Describes one copied native source candidate and the exact open draft revision it may replace.
/// </summary>
/// <remarks>
/// Callers own this value and its bytes. Action request capture makes an independent copy.
/// Reopening a document or changing its contents invalidates the revision, including after Undo.
/// </remarks>
public struct AssetDraftAssignment : ISerializable
{
    /// <summary>
    /// Creates an empty assignment that requires explicit identities and candidate data before execution.
    /// </summary>
    public AssetDraftAssignment() {}

    /// <summary>
    /// Gets or sets the persistent source asset identity.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the currently open document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; }

    /// <summary>
    /// Gets or sets the opaque revision captured before the candidate was edited.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets native source bytes encoded by the owning feature's ordinary source store.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; set; } = [];
}
