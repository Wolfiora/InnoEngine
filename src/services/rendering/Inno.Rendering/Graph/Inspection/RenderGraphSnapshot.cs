using System.Collections.Generic;

namespace Inno.Rendering;

/// <summary>
/// Frozen inspection data for a single final render graph compilation.
/// </summary>
public sealed class RenderGraphSnapshot
{
    internal RenderGraphSnapshot(
        ulong frameIndex,
        bool succeeded,
        IReadOnlyList<RenderGraphPassSnapshot> passes,
        IReadOnlyList<RenderGraphResourceSnapshot> resources,
        IReadOnlyList<RenderGraphDiagnostic> diagnostics,
        int culledPassCount
    ) {
        this.frameIndex = frameIndex;
        this.succeeded = succeeded;
        this.passes = passes;
        this.resources = resources;
        this.diagnostics = diagnostics;
        this.culledPassCount = culledPassCount;
    }

    /// <summary>
    /// The frame whose graph was compiled.
    /// </summary>
    public ulong frameIndex { get; }

    /// <summary>
    /// Whether compilation produced an executable graph.
    /// </summary>
    public bool succeeded { get; }

    /// <summary>
    /// The declared passes, with scheduled passes listed in execution order before culled passes.
    /// </summary>
    public IReadOnlyList<RenderGraphPassSnapshot> passes { get; }

    /// <summary>
    /// The logical graph resources indexed by pass resource uses.
    /// </summary>
    public IReadOnlyList<RenderGraphResourceSnapshot> resources { get; }

    /// <summary>
    /// The compilation diagnostics.
    /// </summary>
    public IReadOnlyList<RenderGraphDiagnostic> diagnostics { get; }

    /// <summary>
    /// The number of passes culled by compilation.
    /// </summary>
    public int culledPassCount { get; }
}
