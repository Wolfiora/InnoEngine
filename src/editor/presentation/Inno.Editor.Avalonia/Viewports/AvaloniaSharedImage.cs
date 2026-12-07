using System.Threading.Tasks;
using Avalonia.Rendering.Composition;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Owns one renderer texture whose contents can be transferred to the Avalonia compositor.
/// </summary>
public abstract class AvaloniaSharedImage
{
    /// <summary>
    /// Gets the renderer-owned destination for the viewport copy.
    /// </summary>
    public abstract PersistentTextureHandle texture { get; }

    /// <summary>
    /// Gets the descriptor used when declaring the destination in the render graph.
    /// </summary>
    public abstract RenderTextureDescriptor descriptor { get; }

    /// <summary>
    /// Attempts to acquire the image for writing without waiting on the compositor.
    /// </summary>
    /// <returns>
    /// Whether the renderer may queue a copy into the image.
    /// </returns>
    public virtual bool TryBeginCopy() => true;

    /// <summary>
    /// Transfers a completed image to the compositor.
    /// </summary>
    /// <param name="interop">
    /// GPU interoperability for the current compositor.
    /// </param>
    /// <param name="surface">
    /// The display surface receiving the image.
    /// </param>
    /// <returns>
    /// Completes when the slot is safe to use for the next producer frame.
    /// </returns>
    public abstract Task PresentAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface
    );

    /// <summary>
    /// Queues renderer retirement on the owner thread and releases the import after presentation completes.
    /// </summary>
    /// <param name="presentation">
    /// The last transfer that may still be using the image.
    /// </param>
    /// <returns>
    /// Completes when the compositor import and native image have been released.
    /// </returns>
    public abstract Task RetireAsync(Task presentation);
}
