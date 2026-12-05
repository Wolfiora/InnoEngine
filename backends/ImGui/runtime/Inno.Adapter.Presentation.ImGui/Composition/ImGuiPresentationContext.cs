using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Presentation.ImGui;

internal sealed class ImGuiPresentationContext : IPresentationContext
{
    private readonly IImGuiPresentationRenderer m_renderer;
    private readonly IPlatformImGuiContext m_context;

    internal ImGuiPresentationContext(
        PresentationBackendOptions options,
        ImGuiContextFlags flags,
        ImGuiInteractionOptions interaction,
        IImGuiPresentationRenderer renderer,
        ImGuiPlatformContextFactory createContext
    ) {
        m_renderer = renderer;
        m_context = createContext(options.platformApplication, options.window, flags, interaction, renderer)
                    ?? throw new InvalidOperationException("The ImGui platform factory returned no context.");
    }

    PlatformTextInputRequest? IPresentationContext.textInputRequest => m_context.textInputRequest;

    void IPresentationContext.SetLayoutFile(string? filePath) => m_context.SetIniFile(filePath);

    bool IPresentationContext.TryGetWindowID(
        uint viewportID,
        out uint windowID
    ) => m_context.TryGetWindowID(viewportID, out windowID);

    void IPresentationContext.LoadLayout(string? settings) => m_context.LoadIniSettings(settings);

    bool IPresentationContext.TryCaptureLayout(
        out string settings,
        bool force
    ) => m_context.TryCaptureIniSettings(out settings, force);

    void IPresentationContext.RenderFrame(
        Action drawFrame,
        Action? prepareFrame
    ) {
        ArgumentNullException.ThrowIfNull(drawFrame);
        _ = m_context.RenderFrame(drawFrame, prepareFrame);
    }

    PresentationTextureHandle IPresentationContext.RegisterTexture(PersistentTextureHandle texture)
        => new(m_renderer.RegisterTexture(texture).value);

    bool IPresentationContext.UnregisterTexture(PresentationTextureHandle texture)
        => texture.isValid && m_renderer.UnregisterTexture(new ImGuiTextureHandle(texture.value));

    void IPresentationContext.DrawImage(
        PresentationTextureHandle texture,
        Vector2 size
    ) {
        if (!texture.isValid)
        {
            throw new ArgumentException("The presentation texture handle is invalid.", nameof(texture));
        }
        m_context.DrawImage(new ImGuiTextureHandle(texture.value), size);
    }

    void IRenderFrameGraphContributor.PrepareFrame(ulong frameIndex) => m_renderer.PrepareFrame(frameIndex);

    void IPresentationContext.DrawViewport(
        string id,
        PresentationTextureHandle texture,
        Vector2 size
    ) => m_context.DrawViewport(id, new ImGuiTextureHandle(texture.value), size);

    IReadOnlyList<PresentationViewportInput> IPresentationContext.CaptureViewportInput() => m_context.CaptureViewportInput();

    void IRenderFrameGraphContributor.AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frameIndex
    ) => m_renderer.AddRenderPasses(graph, frameIndex);

    void IDisposable.Dispose() => m_context.Dispose();
}
