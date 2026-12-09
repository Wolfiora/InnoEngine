using System.Collections.Generic;

namespace Inno.Rendering;

/// <summary>
/// A declared pass and its scheduling outcome without its execution callback.
/// </summary>
public sealed class RenderGraphPassSnapshot
{
    internal RenderGraphPassSnapshot(
        string name,
        RenderPhaseID phase,
        RenderPassKind kind,
        int? executionIndex,
        bool clearsPresentationTarget,
        IReadOnlyList<RenderGraphResourceUseSnapshot> uses,
        IReadOnlyList<RenderGraphAttachmentSnapshot> attachments
    ) {
        this.name = name;
        this.phase = phase;
        this.kind = kind;
        this.executionIndex = executionIndex;
        this.clearsPresentationTarget = clearsPresentationTarget;
        this.uses = uses;
        this.attachments = attachments;
    }

    /// <summary>
    /// The pass name.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// The declared render phase.
    /// </summary>
    public RenderPhaseID phase { get; }

    /// <summary>
    /// The pass command domain.
    /// </summary>
    public RenderPassKind kind { get; }

    /// <summary>
    /// The zero-based execution order, or null if the pass was not scheduled.
    /// </summary>
    public int? executionIndex { get; }

    /// <summary>
    /// Whether this pass clears its presentation target.
    /// </summary>
    public bool clearsPresentationTarget { get; }

    /// <summary>
    /// The declared resource accesses for this pass.
    /// </summary>
    public IReadOnlyList<RenderGraphResourceUseSnapshot> uses { get; }

    /// <summary>
    /// The declared raster attachments for this pass.
    /// </summary>
    public IReadOnlyList<RenderGraphAttachmentSnapshot> attachments { get; }
}
