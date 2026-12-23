using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime;

public sealed partial class Renderer
{
    /// <summary>
    /// Sets the explicit model composition route at a frame boundary.
    /// </summary>
    /// <param name="route">
    /// Ordered model identities, or null for automatic single-model selection.
    /// </param>
    public void SetPrimaryRoute(RenderOutputRoute? route)
    {
        EnsureActive();
        if (m_frameOpen)
        {
            throw new InvalidOperationException("Output routes can only change at a frame boundary.");
        }
        m_primaryRoute = route;
    }

    /// <summary>
    /// Enables or disables automatic model rendering to the host's configured target or primary backbuffer.
    /// Hosts that submit their own view requests disable automatic model rendering.
    /// </summary>
    /// <param name="enabled">
    /// Whether the host collects and renders models automatically.
    /// </param>
    public void SetPrimaryModelOutputEnabled(bool enabled)
    {
        EnsureActive();
        if (m_frameOpen)
        {
            throw new InvalidOperationException("Primary output ownership can only change at a frame boundary.");
        }
        m_primaryModelOutputEnabled = enabled;
    }

    private void CollectModelOutput(
        ContentReadScope content,
        InputSnapshot input,
        RenderOutputInput primaryInput,
        float deltaTime
    ) {
        RenderViewport? viewport = m_primaryPresentationViewport;
        RenderOutputInput outputInput = primaryInput;
        RenderTarget target = RenderTarget.backbuffer;
        if (m_modelOutputTarget is { } offscreen)
        {
            var size = new RenderPresentationSize(offscreen.descriptor.width, offscreen.descriptor.height);
            viewport = new RenderViewport(0, 0, size.width, size.height);
            outputInput = CreateOutputInput(input, size, viewport.Value);
            target = RenderTarget.FromTexture(offscreen);
        }
        if (viewport is { } available)
        {
            CollectModels(
                new RenderOutputSession(
                    "primary",
                    content,
                    available,
                    m_frameIndex,
                    deltaTime,
                    this,
                    outputInput,
                    m_primaryRoute
                ),
                target
            );
        }
    }

    private void CollectModels(
        RenderOutputSession session,
        RenderTarget target
    ) {
        try
        {
            List<RenderExtensionRegistry.RenderModelEntry> applicable = m_scratch.applicableModels;
            foreach (RenderExtensionRegistry.RenderModelEntry entry in m_extensions.extensions.models.models)
            {
                try
                {
                    if (entry.model.CanRender(session))
                    {
                        applicable.Add(entry);
                    }
                }
                catch (Exception exception)
                {
                    PublishFrameIssue(
                        new Diagnostic(
                            "RENDER_MODEL_ACCEPT_FAILED",
                            $"Render model '{entry.id}' failed to inspect output content: {exception}",
                            DiagnosticSeverity.Error,
                            entry.id
                        )
                    );
                }
            }
            if (applicable.Count == 0 && m_frameOverlaySources.Length != 0
                && m_requests.currentRequests.Count == 0 && m_requests.currentCompositions.Count == 0
            ) {
                var overlayOutput = new CompositionRequest(
                    $"Output:{session.id}",
                    target,
                    session.viewport,
                    target.texture?.descriptor.format ?? RenderTextureFormat.RGBA8Srgb,
                    [],
                    1000,
                    session.id
                );
                lock (m_requests)
                {
                    m_requests.EnsureCapacity(1);
                    m_requests.currentCompositions.Add(overlayOutput);
                }
                return;
            }
            if (applicable.Count == 0)
            {
                PublishModelDiagnostic("No rendering model accepts the primary output content.");
                return;
            }
            List<RenderExtensionRegistry.RenderModelEntry> ordered = m_scratch.orderedModels;
            RenderOutputRoute? route = session.route;
            if (route is not null)
            {
                if (route.layers.Count != applicable.Count)
                {
                    PublishModelDiagnostic("The primary output route must name every applicable rendering model exactly once.");
                    return;
                }
                foreach (RenderOutputLayer layer in route.layers)
                {
                    int match = -1;
                    for (int candidate = 0; candidate < applicable.Count; candidate++)
                    {
                        if (applicable[candidate].id == layer.modelID)
                        {
                            match = candidate;
                            break;
                        }
                    }
                    if (match < 0)
                    {
                        PublishModelDiagnostic("The primary output route must name every applicable rendering model exactly once.");
                        return;
                    }
                    ordered.Add(applicable[match]);
                }
            }
            else if (applicable.Count > 1)
            {
                PublishModelDiagnostic(
                    "Multiple rendering models accept the primary output; configure a RenderOutputRoute: "
                    + string.Join(", ", applicable.Select(static entry => entry.id))
                );
                return;
            }
            if (route is null)
            {
                ordered.AddRange(applicable);
            }

            List<RenderRequest> requests = m_scratch.modelRequests;
            RenderTextureFormat? format = null;
            bool requiresTextureTarget = false;
            for (int index = 0; index < ordered.Count; index++)
            {
                RenderExtensionRegistry.RenderModelEntry entry = ordered[index];
                try
                {
                    RenderOutputSession modelSession = route is null
                                                       ? session
                                                       : session.ForLayer(route.layers[index]);
                    RenderModelOutput model = entry.model.Build(modelSession);
                    if (format is RenderTextureFormat selected && selected != model.targetFormat)
                    {
                        PublishModelDiagnostic($"Output models require different target formats: '{selected}' and '{model.targetFormat}'.");
                        return;
                    }
                    format ??= model.targetFormat;
                    requiresTextureTarget |= model.requiresTextureTarget;
                    requests.Add(
                        new RenderRequest(
                            model.name,
                            target,
                            session.viewport,
                            model.pipeline,
                            model.data,
                            1000 + index
                        )
                    );
                }
                catch (Exception exception)
                {
                    PublishFrameIssue(
                        new Diagnostic(
                            "RENDER_MODEL_BUILD_FAILED",
                            $"Render model '{entry.id}' failed to build output: {exception}",
                            DiagnosticSeverity.Error,
                            entry.id
                        )
                    );
                    return;
                }
            }
            bool direct = target.texture is { } texture
                          ? texture.descriptor.format == format
                          : m_device.primaryPresentationEncodesSrgb && !requiresTextureTarget;
            if (requests.Count == 1 && direct)
            {
                Submit(requests[0], replaceQueued: false, session.id);
            }
            else
            {
                SubmitComposition(
                    $"Output:{session.id}",
                    target,
                    session.viewport,
                    format!.Value,
                    requests,
                    priority: 1000,
                    outputID: session.id
                );
            }
        }
        finally
        {
            m_scratch.applicableModels.Clear();
            m_scratch.orderedModels.Clear();
            m_scratch.modelRequests.Clear();
        }
    }
}
