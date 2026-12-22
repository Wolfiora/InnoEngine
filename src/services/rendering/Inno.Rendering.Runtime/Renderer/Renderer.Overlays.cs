using System;
using System.Collections.Generic;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

public sealed partial class Renderer
{
    /// <summary>
    /// Registers a UI-neutral overlay source whose submissions are admitted onto matching outputs from the next frame.
    /// </summary>
    /// <param name="source">
    /// The source owned by the registering module; the module must unregister it before retiring.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The source is already registered.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The rendering owner is retiring.
    /// </exception>
    public void RegisterOverlaySource(IRenderOverlaySource source)
    {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(source);
        lock (m_contributorLock)
        {
            if (m_overlaySources.Contains(source))
            {
                throw new ArgumentException("Overlay source is already registered.", nameof(source));
            }
            m_overlaySources.Add(source);
            m_overlaySnapshot = m_overlaySources.ToArray();
        }
    }

    /// <summary>
    /// Stops admitting a source's overlays from the next frame.
    /// </summary>
    /// <param name="source">
    /// The previously registered source.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the source was registered.
    /// </returns>
    public bool UnregisterOverlaySource(IRenderOverlaySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (m_contributorLock)
        {
            if (!m_overlaySources.Remove(source))
            {
                return false;
            }
            m_overlaySnapshot = m_overlaySources.ToArray();
            return true;
        }
    }

    private void PruneOverlayVersions()
    {
        List<OverlayVersionKey> stale = m_scratch.staleOverlayVersions;
        stale.Clear();
        foreach (KeyValuePair<OverlayVersionKey, OverlayVersion> entry in m_overlayVersions)
        {
            if (Array.IndexOf(m_frameOverlaySources, entry.Key.source) < 0 || entry.Value.frameIndex + 2 < m_frameIndex)
            {
                stale.Add(entry.Key);
            }
        }
        foreach (OverlayVersionKey key in stale)
        {
            m_overlayVersions.Remove(key);
        }
        stale.Clear();
    }

    private bool CollectOverlays(
        string? outputID,
        RenderViewport viewport
    ) {
        List<RenderLayerCompositor.OverlayLayer> admitted = m_scratch.overlays;
        admitted.Clear();
        if (outputID is null || m_frameOverlaySources.Length == 0)
        {
            return false;
        }
        var context = new RenderOverlayContext(outputID, viewport.width, viewport.height, m_frameIndex);
        List<RenderOverlay> candidates = m_scratch.overlayCandidates;
        foreach (IRenderOverlaySource source in m_frameOverlaySources)
        {
            candidates.Clear();
            try
            {
                source.CollectOverlays(context, candidates);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                PublishFrameIssue(
                    new Diagnostic(
                        "RENDER_OVERLAY_SOURCE_FAILED",
                        $"Overlay source '{source.GetType().Name}' failed for output '{outputID}': {exception}",
                        DiagnosticSeverity.Error,
                        outputID
                    )
                );
                continue;
            }
            foreach (RenderOverlay overlay in candidates)
            {
                if (TryAdmitOverlay(source, context, overlay, out RenderLayerCompositor.OverlayLayer layer))
                {
                    admitted.Add(layer);
                }
            }
        }
        candidates.Clear();
        return admitted.Count != 0;
    }

    private bool TryAdmitOverlay(
        IRenderOverlaySource source,
        RenderOverlayContext context,
        RenderOverlay? overlay,
        out RenderLayerCompositor.OverlayLayer layer
    ) {
        layer = default;
        string? rejection = null;
        if (overlay is null)
        {
            rejection = "a null submission";
        }
        else if (overlay.outputID != context.outputID)
        {
            rejection = $"a submission for output '{overlay.outputID}'";
        }
        else if (overlay.destination.x + overlay.destination.width > context.width
                 || overlay.destination.y + overlay.destination.height > context.height
        ) {
            rejection = $"destination {overlay.destination} outside the {context.width}x{context.height} output";
        }
        else
        {
            var key = new OverlayVersionKey(source, overlay.outputID, overlay.textureID);
            PersistentTextureHandle texture = default;
            RenderTextureDescriptor? descriptor = null;
            if (m_overlayVersions.TryGetValue(key, out OverlayVersion last) && overlay.version < last.version)
            {
                rejection = $"stale version {overlay.version} after version {last.version}";
            }
            else if (overlay.recordLayer is null && overlay.draws is null
                     && !m_resourceService.TryBorrowTexture(overlay.textureID, overlay.version, out texture, out descriptor)
            ) {
                rejection = $"texture '{overlay.textureID}' that is not live at revision {overlay.version}";
            }
            else if (descriptor is not null
                     && ((descriptor.usage & RenderTextureUsage.Sampled) == 0
                         || !m_device.capabilities.SupportsSampled(descriptor.format))
            ) {
                rejection = $"texture '{overlay.textureID}' that cannot be sampled";
            }
            else
            {
                m_overlayVersions[key] = new OverlayVersion(overlay.version, m_frameIndex);
                layer = new RenderLayerCompositor.OverlayLayer(source.GetType().Name, context, overlay, texture, descriptor);
                return true;
            }
        }
        PublishOverlayRejection(source.GetType().Name, context.outputID, rejection);
        return false;
    }

    private RenderLayerCompositor.OverlayStage? CreateOverlayStage(IReadOnlyList<RenderLayerCompositor.OverlayLayer> overlays)
        => overlays.Count == 0
           ? null
           : new RenderLayerCompositor.OverlayStage(
               overlays,
               m_uploads,
               m_resourceService,
               (
                   layer,
                   reason
               ) => PublishOverlayRejection(layer.sourceName, layer.output.outputID, reason)
           );

    private void PublishOverlayRejection(
        string sourceName,
        string outputID,
        string reason
    ) => PublishFrameIssue(
        new Diagnostic(
            "RENDER_OVERLAY_REJECTED",
            $"Overlay source '{sourceName}' submitted {reason} for output '{outputID}'.",
            DiagnosticSeverity.Error,
            outputID
        )
    );

    private bool TryCreateOverlayComposition(
        RenderRequest request,
        out CompositionRequest composition
    ) {
        RenderTextureFormat format = request.target.texture?.descriptor.format ?? RenderTextureFormat.RGBA8Srgb;
        composition = new CompositionRequest(
            request.name,
            request.target,
            request.viewport,
            format,
            [request],
            request.priority,
            request.outputID
        );
        if (m_device.capabilities.SupportsRenderTarget(format) && m_device.capabilities.SupportsSampled(format))
        {
            return true;
        }
        PublishOverlayRejection(nameof(Renderer), request.outputID!, $"an output that cannot compose overlays in '{format}'");
        return false;
    }

    private readonly record struct OverlayVersionKey(
        IRenderOverlaySource source,
        string outputID,
        RenderPersistentResourceID textureID
    );

    private readonly record struct OverlayVersion(
        long version,
        ulong frameIndex
    );
}
