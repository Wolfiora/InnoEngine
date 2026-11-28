using System;
using Inno.Core.Serialization;
using Inno.Rendering;

namespace Inno.Editor.Shaders;

/// <summary>
/// Supplies the document revision, identity, stage and position of a new explicit Shader output.
/// </summary>
/// <remarks>
/// Execution uses shared History and returns nodeID and stageID text values with the owning asset reference.
/// Target-based graphs reject explicit outputs; creation does not change selection or save the source.
/// </remarks>
public sealed class ShaderOutputCreation : ISerializable
{
    /// <summary>
    /// Gets or sets the open document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; } = default;

    /// <summary>
    /// Gets or sets the opaque graph revision captured before preparing this request.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the new output node identity.
    /// </summary>
    [SerializableProperty]
    public string nodeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Shader stage implemented by the output.
    /// </summary>
    [SerializableProperty]
    public ShaderStage stage { get; set; } = ShaderStage.Vertex;

    /// <summary>
    /// Gets or sets the horizontal graph-space position.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; } = 0;

    /// <summary>
    /// Gets or sets the vertical graph-space position.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; } = 0;
}
