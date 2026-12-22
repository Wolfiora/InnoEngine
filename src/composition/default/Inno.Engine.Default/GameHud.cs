using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.UI;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

/// <summary>
/// Connects a session's game document to action routing and the active output.
/// The document survives presentation device changes.
/// </summary>
public sealed class GameHud : IRenderOverlaySource, IDisposable
{
    private readonly HudGeometry m_geometry = new();
    private readonly UIModule m_ui;
    private readonly IDisposable m_delivery;
    private UICompositionAdapter? m_adapter;
    private Renderer? m_renderer;
    private string? m_outputID;
    private RenderViewport? m_viewport;
    private Vector2 m_scale = new(1f, 1f);

    /// <summary>
    /// Creates the input route before the first gameplay frame.
    /// </summary>
    /// <param name="session">
    /// The Play or Player session containing the input and UI modules.
    /// </param>
    public GameHud(RuntimeSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        m_ui = session.modules.Get<UIModule>();
        m_delivery = session.modules.Get<InputModule>().RegisterActionDelivery(Deliver);
    }

    /// <summary>
    /// Maps logical pointer units to physical output pixels.
    /// </summary>
    /// <param name="viewport">
    /// Physical game rectangle or null while hidden.
    /// </param>
    /// <param name="scaleX">
    /// Physical pixels per logical horizontal unit.
    /// </param>
    /// <param name="scaleY">
    /// Physical pixels per logical vertical unit.
    /// </param>
    public void Resize(
        RenderViewport? viewport,
        float scaleX = 1f,
        float scaleY = 1f
    ) {
        m_viewport = viewport;
        m_scale = new Vector2(scaleX, scaleY);
        if (viewport is { } area) m_ui.hudSurface?.Resize(area.width, area.height, scaleY);
    }

    /// <summary>
    /// Selects a game output at a frame boundary. Detach before retiring the renderer.
    /// </summary>
    /// <param name="renderer">
    /// The active renderer or null when releasing the presentation device.
    /// </param>
    /// <param name="outputID">
    /// The game output identity or null to suppress the overlay on other views.
    /// </param>
    public void Bind(
        Renderer? renderer,
        string? outputID
    ) {
        m_outputID = outputID;
        if (ReferenceEquals(m_renderer, renderer)) return;
        m_renderer?.UnregisterOverlaySource(this);
        m_geometry.Detach();
        m_renderer = renderer;
        renderer?.RegisterOverlaySource(this);
    }

    /// <inheritdoc/>
    public void CollectOverlays(
        RenderOverlayContext context,
        ICollection<RenderOverlay> overlays
    ) {
        if (context.outputID != m_outputID || m_ui.hudSurface is not { } surface || m_renderer is null) return;

        surface.Resize(context.width, context.height, m_scale.y);
        if (m_adapter is null)
        {
            m_ui.SetInputProjection(surface.context, Project);
            m_adapter = new UICompositionAdapter("primary", surface, m_geometry, ownsSurface: false);
        }
        UICompositionSubmission submission = m_adapter.SubmitFrame(m_ui.Render(surface.context));
        var area = new RenderViewport(0, 0, context.width, context.height);
        List<RenderOverlayDraw> draws = m_geometry.Prepare(submission.frame, m_renderer.resources, area);
        if (draws.Count == 0) return;
        overlays.Add(new RenderOverlay(context.outputID, checked((long)submission.version), area, draws));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_delivery.Dispose();
        Bind(null, null);
        m_adapter?.Dispose();
        m_adapter = null;
    }

    private Vector2? Project(Vector2 point)
    {
        if (m_viewport is not { } area || point.x < 0 || point.y < 0 || point.x >= area.width || point.y >= area.height)
        {
            return null;
        }
        return new Vector2((point.x + area.x) / m_scale.x, (point.y + area.y) / m_scale.y);
    }

    private void Deliver(InputDeliveryFrame delivery)
    {
        if (m_ui.hudSurface is not { } surface) return;
        RenderViewport area = m_viewport.GetValueOrDefault();
        if (m_viewport.HasValue) surface.Resize(area.width, area.height, m_scale.y);
        var origin = new Vector2(area.x / m_scale.x, area.y / m_scale.y);
        m_ui.UpdateHud(new UIInputSnapshot(delivery.raw, origin, m_scale), delivery.Consume);
    }
}
