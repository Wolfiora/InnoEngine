using System.Collections.Generic;
using Inno.Core.Collections;
using Inno.Rendering;

namespace Inno.Editor.Shaders;

/// <summary>
/// Identifies a pass or one of its authored stages and the nodes visible in that scope.
/// </summary>
public sealed class ShaderGraphView
{
    internal ShaderGraphView(
        string pass,
        GraphNodeID? stageID,
        ShaderStage stage,
        IReadOnlySet<GraphNodeID> nodes
    ) {
        this.pass = pass;
        this.stageID = stageID;
        this.stage = stage;
        this.nodes = nodes;
    }

    /// <summary>
    /// Gets the authored pass name, or the empty string for an unassigned stage.
    /// </summary>
    public string pass { get; }

    /// <summary>
    /// Gets the stable stage output identity, or null for an entire pass.
    /// </summary>
    public GraphNodeID? stageID { get; }

    /// <summary>
    /// Gets the declared stage kind, or None for a pass or a stage with unreadable settings.
    /// </summary>
    public ShaderStage stage { get; }

    /// <summary>
    /// Gets the identities of the existing nodes within the scope.
    /// </summary>
    public IReadOnlySet<GraphNodeID> nodes { get; }
}
