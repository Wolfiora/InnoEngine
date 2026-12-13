using System;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Stores Editor-only parameter presentation by stable binding identity in the Shader's authoring graph.
/// </summary>
public sealed class ShaderParameterPresentation : ISerializable
{
    /// <summary>
    /// Gets or sets the Material Inspector section; empty uses the standard Parameters section.
    /// </summary>
    [SerializableProperty]
    public string group { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the hover description without adding a permanent paragraph.
    /// </summary>
    [SerializableProperty]
    public string description { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether this Material-owned parameter appears in ordinary Material Inspectors.
    /// </summary>
    [SerializableProperty]
    public bool visible { get; set; } = true;

    /// <summary>
    /// Gets or sets whether a scalar Float control uses the declared editing bounds.
    /// </summary>
    [SerializableProperty]
    public bool hasRange { get; set; }

    /// <summary>
    /// Gets or sets the inclusive editing minimum; existing values are not changed by presentation metadata.
    /// </summary>
    [SerializableProperty]
    public double minimum { get; set; }

    /// <summary>
    /// Gets or sets the inclusive editing maximum.
    /// </summary>
    [SerializableProperty]
    public double maximum { get; set; } = 1;
}
