using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Presentation;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Presentation.ImGui;

internal sealed class Sdl3ImGuiPresentationContext : IPresentationContext
{
    private readonly IImGuiPresentationRenderer m_renderer;
    private readonly PlatformImGuiContext m_context;

    internal Sdl3ImGuiPresentationContext(
        PresentationBackendOptions options,
        ImGuiInteractionOptions interaction,
        IImGuiPresentationRenderer renderer
    ) {
        if (options.platformApplication is not Sdl3PlatformApplication application
            || options.window is not Sdl3PlatformWindow window)
        {
            throw new NotSupportedException("SDL3 ImGui integration requires an SDL3 application and window.");
        }

        m_renderer = renderer;
        m_context = application.CreateImGuiContext(window, ToImGuiFlags(options.features), interaction, renderer);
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
