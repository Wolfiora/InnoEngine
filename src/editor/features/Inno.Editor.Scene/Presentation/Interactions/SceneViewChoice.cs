using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

internal sealed class SceneViewChoice : ISerializable
{
    /// <summary>
    /// The viewport identifier from rendering/viewports.
    /// </summary>
    [SerializableProperty]
    public string viewportID { get; set; } = string.Empty;

    /// <summary>
    /// The active scene identity observed when reading this viewport.
    /// </summary>
    [SerializableProperty]
    public Guid sceneID { get; set; }

    /// <summary>
    /// ID from the current mode or tool choices.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;
}
