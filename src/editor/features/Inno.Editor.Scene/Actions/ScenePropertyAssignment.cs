using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Carries a proposed serialized property assignment without retaining its target or plugin types.
/// </summary>
/// <remarks>
/// This mutable request value belongs to its caller. CreateRequest copies it through Core Serialization before queueing or sharing it.
/// Obtain encoded values through SceneEdits.CreatePropertyAssignment; execution revalidates the current property's contract.
/// </remarks>
public sealed class ScenePropertyAssignment : ISerializable
{
    /// <summary>
    /// Gets or sets the exact persistent property key supplied by the property query.
    /// </summary>
    [SerializableProperty]
    public string property { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the expected declared value contract; mismatches reject the operation before mutation.
    /// </summary>
    [SerializableProperty]
    public string valueContract { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets caller-owned Core Serialization bytes for the proposed value.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; set; } = [];
}
