using System.Collections.Generic;
using System.Collections.ObjectModel;
using Inno.Core.Collections;

namespace Inno.Editor.Shaders;

/// <summary>
/// Contains labels derived from the declared Shader interface, keyed by persistent graph identity.
/// </summary>
public sealed class ShaderGraphLabels
{
    internal ShaderGraphLabels(
        Dictionary<GraphNodeID, string> titles,
        Dictionary<GraphEndpoint, string> ports
    ) {
        this.titles = new ReadOnlyDictionary<GraphNodeID, string>(titles);
        this.ports = new ReadOnlyDictionary<GraphEndpoint, string>(ports);
    }

    /// <summary>
    /// Gets labels for nodes with a declared Shader interface or source function.
    /// </summary>
    public IReadOnlyDictionary<GraphNodeID, string> titles { get; }

    /// <summary>
    /// Gets display labels for stage and source ports without changing the underlying port identities.
    /// </summary>
    public IReadOnlyDictionary<GraphEndpoint, string> ports { get; }
}
