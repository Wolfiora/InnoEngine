using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Carries a proposed serialized property assignment without retaining its target or plugin types.
/// </summary>
/// <remarks>
/// This mutable request value belongs to its caller. CreateRequest copies it through Core Serialization before queueing or sharing it.
/// Supply JSON using the property query's contract.
/// Execution revalidates the current property before changing any target.
/// </remarks>
public struct ScenePropertyAssignment : ISerializable
{
    /// <summary>
    /// Creates an empty assignment with no property or value.
    /// </summary>
    public ScenePropertyAssignment() {}

    /// <summary>
    /// Gets or sets the persistent ID of one selected Play target for a per-object replacement.
    /// Supply one assignment per selected target for the same property, or omit this on every assignment to apply all to all.
    /// The ID only pairs values with exact references provided separately by the action.
    /// </summary>
    [SerializableProperty]
    public Guid? targetID { get; set; }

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
    /// Gets or sets an optional public scalar component, or Euler axis such as euler.x.
    /// Null replaces the whole value; a component assignment preserves every target's other components.
    /// </summary>
    [SerializableProperty]
    public string? componentName { get; set; }

    /// <summary>
    /// Gets or sets structured JSON for the proposed value.
    /// Scene and asset references use tokens returned by the owning SceneQueries property capture.
    /// </summary>
    [SerializableProperty]
    public string? json { get; set; }

    /// <summary>
    /// Gets or sets the observed JSON value required by a paused Play replacement.
    /// </summary>
    [SerializableProperty]
    public string? expectedJson { get; set; }
}
