namespace Inno.Rendering;

/// <summary>
/// A declared access to a logical render graph resource.
/// </summary>
public sealed class RenderGraphResourceUseSnapshot
{
    internal RenderGraphResourceUseSnapshot(
        int resourceIndex,
        bool reads,
        bool writes,
        string kind
    ) {
        this.resourceIndex = resourceIndex;
        this.reads = reads;
        this.writes = writes;
        this.kind = kind;
    }

    /// <summary>
    /// The index into the capture's resource list.
    /// </summary>
    public int resourceIndex { get; }

    /// <summary>
    /// Whether the pass reads the resource.
    /// </summary>
    public bool reads { get; }

    /// <summary>
    /// Whether the pass writes the resource.
    /// </summary>
    public bool writes { get; }

    /// <summary>
    /// The usage declared by the pass.
    /// </summary>
    public string kind { get; }
}
