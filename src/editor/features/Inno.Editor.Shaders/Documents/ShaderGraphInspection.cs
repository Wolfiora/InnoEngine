using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Inno.Core.Collections;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Contains provider-free Shader graph port and diagnostic snapshots; no collection can mutate the owning document.
/// </summary>
public sealed class ShaderGraphInspection
{
    internal ShaderGraphInspection(
        IReadOnlyDictionary<GraphNodeID, ShaderNodePort[]> ports,
        IEnumerable<GraphEndpoint> missingPorts,
        IDictionary<GraphNodeID, string> nodeErrors
    ) {
        this.ports = new ReadOnlyDictionary<GraphNodeID, IReadOnlyList<ShaderNodePort>>(
            ports.ToDictionary(
                static pair => pair.Key,
                static pair => (IReadOnlyList<ShaderNodePort>)Array.AsReadOnly(pair.Value.ToArray())
            )
        );
        this.missingPorts = Array.AsReadOnly(missingPorts.ToArray());
        this.nodeErrors = new ReadOnlyDictionary<GraphNodeID, string>(new Dictionary<GraphNodeID, string>(nodeErrors));
    }

    /// <summary>
    /// Gets typed ports by persistent graph node identity, including retained unavailable declarations.
    /// </summary>
    public IReadOnlyDictionary<GraphNodeID, IReadOnlyList<ShaderNodePort>> ports { get; }

    /// <summary>
    /// Gets endpoints whose definitions are unavailable in the current imported sources.
    /// </summary>
    public IReadOnlyList<GraphEndpoint> missingPorts { get; }

    /// <summary>
    /// Gets neutral errors by node identity without retaining provider exceptions.
    /// </summary>
    public IReadOnlyDictionary<GraphNodeID, string> nodeErrors { get; }
}
