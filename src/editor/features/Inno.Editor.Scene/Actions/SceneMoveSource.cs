using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Captures the source hierarchy of one ordered move target when the gesture begins.
/// </summary>
public struct SceneMoveSource : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent identity of the scene containing the object.
    /// </summary>
    [SerializableProperty]
    public Guid sceneID { get; set; }

    /// <summary>
    /// Gets or sets the hierarchy revision observed in that scene.
    /// </summary>
    [SerializableProperty]
    public ulong hierarchyRevision { get; set; }
}
