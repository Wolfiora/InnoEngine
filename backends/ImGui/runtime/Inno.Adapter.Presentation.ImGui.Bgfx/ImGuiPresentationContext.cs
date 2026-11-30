using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Presentation;
using Inno.Adapter.Presentation.ImGui;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Presentation.ImGui;

internal sealed class ImGuiPresentationContext : IPresentationContext
{
    private readonly Sdl3PlatformApplication m_application;
    private readonly Sdl3PlatformWindow m_window;
    private readonly BgfxImGuiRenderer m_renderer;
    private readonly PlatformImGuiContext m_context;
    private bool m_disposed;

    internal ImGuiPresentationContext(
        PresentationBackendOptions options,
        ImGuiInteractionOptions interaction
    ) {
        ArgumentNullException.ThrowIfNull(options);
        m_application = options.platformApplication as Sdl3PlatformApplication
                        ?? throw new NotSupportedException(
                            "The built-in ImGui presentation requires the selected platform adapter to support SDL3 integration."
                        );
        m_window = options.window as Sdl3PlatformWindow
                   ?? throw new NotSupportedException(
                       "The built-in ImGui presentation requires a window created by the selected SDL3 platform adapter."
                   );

        GraphicsPipelineDescriptor pipeline = BgfxImGuiShaderArtifacts.Load(options.renderDevice.capabilities.backend);
        m_renderer = new BgfxImGuiRenderer(options.renderDevice, pipeline);
        try
        {
            m_context = m_application.CreateImGuiContext(
                m_window,
                ToImGuiFlags(options.features),
                interaction,
                m_renderer
            );
        }
        catch
        {
            m_renderer.Dispose();
            throw;
        }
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

    void IDisposable.Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_application.DestroyImGuiContext(m_window);
        m_disposed = true;
    }

    private static ImGuiContextFlags ToImGuiFlags(PresentationFeatures features)
    {
        ImGuiContextFlags result = ImGuiContextFlags.None;
        if ((features & PresentationFeatures.MultipleWindows) != 0)
        {
            result |= ImGuiContextFlags.EnableViewports;
        }
        if ((features & PresentationFeatures.Docking) != 0)
        {
            result |= ImGuiContextFlags.EnableDocking;
        }
        if ((features & PresentationFeatures.SmoothResize) != 0)
        {
            result |= ImGuiContextFlags.EnableSmoothResize;
        }
        return result;
    }
}
