using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Shaders;

/// <summary>
/// Copies a neutral Shader graph fragment into an explicitly versioned destination.
/// </summary>
/// <remarks>
/// The caller owns this value. Action capture copies it through Core Serialization; execution rejects stale document revisions.
/// References and source bytes do not grant permission to edit read-only assets or another workspace.
/// </remarks>
public sealed class ShaderGraphPaste : ISerializable
{
    /// <summary>
    /// Gets or sets the open destination document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; } = default;

    /// <summary>
    /// Gets or sets the opaque destination revision captured before paste.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the independent GraphDocumentCodec bytes returned by a copy operation.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; set; } = [];

    /// <summary>
    /// Gets or sets the source asset identity returned with the copied fragment.
    /// </summary>
    [SerializableProperty]
    public Guid sourceAssetID { get; set; } = default;

    /// <summary>
    /// Gets or sets the explicit destination stage, or empty when the fragment preserves its own stage.
    /// </summary>
    [SerializableProperty]
    public string stageID { get; set; } = string.Empty;
}
