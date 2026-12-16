using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.UI.Runtime;

/// <summary>
/// Owns one screen-space UI context and its neutral frame stream for one view.
/// </summary>
/// <remarks>
/// The host creates and closes this surface on the UI owner thread. It submits frames in capture order
/// to one render consumer, with a resource namespace distinct from every other surface and lifetime.
/// The host supplies the routed input and source-to-target mapping for the current view.
/// </remarks>
public sealed class UIRenderSurface
{
    private readonly IUIService m_ui;
    private readonly HashSet<UIMeshHandle> m_meshes = [];
    private readonly HashSet<UITextureHandle> m_textures = [];

    private UIContextOptions m_viewport;
    private bool m_closed;

    /// <summary>
    /// Allocates the context for a host view. The view must close before the session's UI service.
    /// </summary>
    /// <param name="ui">
    /// The borrowed UI service of the running session.
    /// </param>
    /// <param name="options">
    /// The initial destination pixel size and density.
    /// </param>
    public UIRenderSurface(
        IUIService ui,
        UIContextOptions options
    ) {
        ArgumentNullException.ThrowIfNull(ui);
        m_ui = ui;
        m_viewport = options;
        this.context = ui.CreateContext(options);
    }

    /// <summary>
    /// Gets the context to use with the session service for document, element and event operations.
    /// The handle is valid only during this surface's lifetime.
    /// </summary>
    public UIContextHandle context { get; }

    /// <summary>
    /// Gets the current destination width in pixels.
    /// </summary>
    public int width => m_viewport.width;

    /// <summary>
    /// Gets the current destination height in pixels.
    /// </summary>
    public int height => m_viewport.height;

    /// <summary>
    /// Gets the current physical-to-logical pixel density.
    /// </summary>
    public float density => m_viewport.density;

    /// <summary>
    /// Sets the view's current pixel dimensions and density before routing new input to it.
    /// </summary>
    /// <param name="width">
    /// Positive destination width in pixels.
    /// </param>
    /// <param name="height">
    /// Positive destination height in pixels.
    /// </param>
    /// <param name="density">
    /// Ratio of physical pixels to density-independent pixels for the current output.
    /// </param>
    public void Resize(
        int width,
        int height,
        float density
    ) {
        ObjectDisposedException.ThrowIf(m_closed, this);
        var viewport = new UIContextOptions(m_viewport.name, width, height, density);
        if (viewport != m_viewport)
        {
            m_ui.SetViewport(context, width, height, density);
            m_viewport = viewport;
        }
    }

    /// <summary>
    /// Updates layout and dispatches the already routed input, then captures a neutral frame delta.
    /// </summary>
    /// <param name="input">
    /// Input and mapping for this view. The caller supplies each transition batch once.
    /// </param>
    /// <returns>
    /// An immutable delta to be submitted in order. The consumer owns any GPU resources it creates.
    /// </returns>
    public UIRenderFrame Capture(UIInputSnapshot input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(m_closed, this);
        m_ui.Update(context, input);
        UIRenderFrame frame = m_ui.Render(context);
        foreach (UIMeshUpdate entry in frame.meshUpdates)
        {
            m_meshes.Add(entry.mesh);
        }
        foreach (UITextureUpdate entry in frame.textureUpdates)
        {
            m_textures.Add(entry.texture);
        }
        m_meshes.ExceptWith(frame.releasedMeshes);
        m_textures.ExceptWith(frame.releasedTextures);
        return frame;
    }

    /// <summary>
    /// Closes the context and transfers remaining retirement to the render consumer.
    /// </summary>
    /// <returns>
    /// The command-free terminal delta. Submit it to the same consumer after its previous frames.
    /// Subsequent close calls return an empty delta.
    /// </returns>
    public UIRenderFrame Close()
    {
        if (m_closed)
        {
            return UIRenderFrame.empty;
        }

        UIRenderFrame frame = UIRenderFrame.CreateRetirement(m_meshes.ToArray(), m_textures.ToArray());
        m_ui.DestroyContext(context);
        m_closed = true;
        m_meshes.Clear();
        m_textures.Clear();
        return frame;
    }
}
