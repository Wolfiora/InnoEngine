namespace Inno.Rendering;

/// <summary>
/// A named shader or attachment resource declared in one frame graph.
/// </summary>
public sealed class RenderGraphResourceSnapshot
{
    internal RenderGraphResourceSnapshot(
        string name,
        bool imported,
        int? physicalSlot,
        RenderTextureDescriptor? texture,
        RenderBufferDescriptor? buffer
    ) {
        this.name = name;
        this.imported = imported;
        this.physicalSlot = physicalSlot;
        this.texture = texture;
        this.buffer = buffer;
    }

    /// <summary>
    /// The logical resource name.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Whether this resource was imported.
    /// </summary>
    public bool imported { get; }

    /// <summary>
    /// The assigned transient slot within this resource kind, or null if none was assigned.
    /// </summary>
    public int? physicalSlot { get; }

    /// <summary>
    /// The texture descriptor for a texture resource.
    /// </summary>
    public RenderTextureDescriptor? texture { get; }

    /// <summary>
    /// The buffer descriptor for a buffer resource.
    /// </summary>
    public RenderBufferDescriptor? buffer { get; }
}
