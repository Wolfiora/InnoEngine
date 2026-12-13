using System.Collections.Generic;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Supplies UI-neutral overlays for rendering outputs; registered by the owning module through
/// <see cref="RenderRuntime.RegisterOverlaySource"/>.
/// </summary>
public interface IRenderOverlaySource
{
    /// <summary>
    /// Adds this source's overlays for one output, in back-to-front order.
    /// </summary>
    /// <param name="context">
    /// The output identity, physical extent and frame being recorded.
    /// </param>
    /// <param name="overlays">
    /// Receives submissions. A source may acquire or update its own textures before adding them.
    /// </param>
    /// <remarks>
    /// Called on the render thread at a resource-mutation safety point while the frame graph is built.
    /// If the call throws, none of its submissions for this output are admitted in this frame.
    /// </remarks>
    void CollectOverlays(
        RenderOverlayContext context,
        ICollection<RenderOverlay> overlays
    );
}
