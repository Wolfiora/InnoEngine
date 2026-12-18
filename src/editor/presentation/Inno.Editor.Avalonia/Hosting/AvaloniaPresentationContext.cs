using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Editor.PlayMode;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaPresentationContext(
    AvaloniaPlatformWindow window,
    AvaloniaViewportPresenter presenter,
    Func<string, AvaloniaWorkerOutput?> createOutput,
    bool raiseSettingsDuringAssetDrag
) : IPresentationContext
{
    private readonly Dictionary<PresentationTextureHandle, PersistentTextureHandle> m_textures = [];
    private readonly List<AvaloniaViewport> m_inputViewports = new(2);
    private readonly HashSet<AvaloniaPreviewControl> m_previews = [];
    private readonly Dictionary<string, WorkerOutput> m_outputs = CreateOutputs(createOutput);
    private AvaloniaViewport? m_currentViewport;
    private ulong m_nextTexture;
    private string m_previousLayout = string.Empty;
    private AvaloniaWorkbenchLayout? m_restoredLayout;
    private EditorWorkbench? m_workbench;

    /// <inheritdoc/>
    public PlatformTextInputRequest? textInputRequest => null;

    /// <inheritdoc/>
    public bool TryGetWindowID(
        uint viewportID,
        out uint windowID
    ) => window.TryGetWindowID(viewportID, out windowID);

    /// <inheritdoc/>
    public void SetLayoutFile(string? filePath)
    {
        if (filePath is not null)
        {
            throw new NotSupportedException("The Editor project owns Avalonia layout persistence.");
        }
    }

    /// <inheritdoc/>
    public void LoadLayout(string? settings)
    {
        m_restoredLayout = AvaloniaWorkbenchLayout.Read(settings);
        if (m_restoredLayout is not { } layout)
        {
            return;
        }
        window.RestorePlacement(layout);
        m_previousLayout = layout.Capture();
        m_workbench?.RestoreLayout(layout);
    }

    /// <inheritdoc/>
    public bool TryCaptureLayout(
        out string settings,
        bool force = false
    ) {
        (int width, int height) = window.normalSize;
        settings = m_workbench?.CaptureLayout(width, height, window.lastVisibleState, force).Capture() ?? m_previousLayout;
        if (!force && StringComparer.Ordinal.Equals(m_previousLayout, settings))
        {
            return false;
        }
        m_previousLayout = settings;
        return true;
    }

    /// <inheritdoc/>
    public void RenderFrame(
        Action drawFrame,
        Action? prepareFrame = null
    ) {
        ArgumentNullException.ThrowIfNull(drawFrame);
        presenter.ClearDrawRequests();
        m_inputViewports.Clear();
        prepareFrame?.Invoke();
        drawFrame();
        foreach (AvaloniaPreviewControl preview in m_previews)
        {
            preview.Advance();
        }
    }

    /// <inheritdoc/>
    public PresentationTextureHandle RegisterTexture(PersistentTextureHandle texture)
    {
        if (!texture.isValid)
        {
            throw new ArgumentException("A resident texture is required.", nameof(texture));
        }
        var handle = new PresentationTextureHandle(checked(++m_nextTexture));
        m_textures.Add(handle, texture);
        return handle;
    }

    /// <inheritdoc/>
    public bool UnregisterTexture(PresentationTextureHandle texture)
    {
        if (!m_textures.Remove(texture))
        {
            return false;
        }
        presenter.ClearDrawRequests(texture);
        return true;
    }

    /// <inheritdoc/>
    public void DrawImage(
        PresentationTextureHandle texture,
        Vector2 size
    ) {
        if (m_currentViewport is not { } viewport || !m_textures.TryGetValue(texture, out PersistentTextureHandle source))
        {
            throw new InvalidOperationException("A registered texture must be drawn within an active Avalonia viewport.");
        }
        if (TopLevel.GetTopLevel(viewport) is Window host && window.TryGetViewportID(host, out _))
        {
            presenter.Draw(viewport, texture, source);
        }
    }

    /// <inheritdoc/>
    public void DrawViewport(
        string id,
        PresentationTextureHandle texture,
        Vector2 size
    ) {
        if (m_currentViewport is not { } viewport || id != viewport.id)
        {
            throw new InvalidOperationException($"Viewport '{id}' is outside its current draw scope.");
        }
        DrawImage(texture, size);
        m_inputViewports.Add(viewport);
    }

    /// <inheritdoc/>
    public IReadOnlyList<PresentationViewportInput> CaptureViewportInput()
    {
        // Only presented images are eligible. Focus and hover can change between drawing and dispatch.
        var inputs = new List<PresentationViewportInput>(m_inputViewports.Count);
        foreach (AvaloniaViewport viewport in m_inputViewports)
        {
            if (viewport.IsEffectivelyVisible && CaptureInput(viewport) is { } input)
            {
                inputs.Add(input);
            }
        }
        return inputs;
    }

    /// <inheritdoc/>
    public void PrepareFrame(ulong frameIndex) => presenter.PrepareFrame();

    /// <inheritdoc/>
    public void AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frameIndex
    ) => presenter.AddRenderPasses(graph, frameIndex);

    /// <inheritdoc/>
    public async Task RetireAsync()
    {
        foreach (WorkerOutput output in m_outputs.Values)
        {
            await output.RetireAsync();
        }
        m_workbench?.CloseFloatingWindows();
        await presenter.RetireAsync();

        if (m_workbench is not null && ElementComposition.GetElementVisual(window.window) is { } visual)
        {
            // Shutdown has detached the plugin tabs. Drain their queued layout and composition work
            // before synchronous product disposal waits for the collectible assemblies.
            window.window.UpdateLayout();
            await visual.Compositor.RequestCommitAsync();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (WorkerOutput output in m_outputs.Values)
        {
            output.surface?.Dispose();
        }
        m_outputs.Clear();
        m_inputViewports.Clear();
        presenter.Dispose();
        m_textures.Clear();
        window.window.Content = null;
        m_workbench = null;
        theme.Retire();
    }

    internal AvaloniaTheme theme { get; } = new(Application.Current);

    internal AvaloniaPlatformWindow window { get; } = window;

    internal AvaloniaEditorZoom zoom { get; } = new();

    internal bool raiseSettingsDuringAssetDrag { get; } = raiseSettingsDuringAssetDrag;

    internal void Mount(EditorWorkbench workbench)
    {
        if (m_restoredLayout is { } layout)
        {
            workbench.RestoreLayout(layout);
        }
        window.window.Content = zoom.Wrap(workbench);
        m_workbench = workbench;
    }

    internal void DrawIn(
        AvaloniaViewport viewport,
        Action draw
    ) {
        m_currentViewport = viewport;
        try
        {
            draw();
        }
        finally
        {
            m_currentViewport = null;
        }
    }

    internal void DetachViewport(AvaloniaViewport viewport)
    {
        m_inputViewports.Remove(viewport);
        presenter.Release(viewport);
    }

    internal void AttachPreview(AvaloniaPreviewControl preview) => m_previews.Add(preview);

    internal void DetachPreview(AvaloniaPreviewControl preview) => m_previews.Remove(preview);

    internal bool SupportsOutput(string viewportID) => m_outputs[viewportID].surface is not null;

    internal bool UsesComposition(string viewportID) => m_outputs[viewportID].surface is { usesComposition: true };

    internal bool PresentOutput(
        AvaloniaViewport viewport,
        AvaloniaViewportSession session,
        bool inputBlocked,
        out bool retainingImage
    ) {
        retainingImage = false;
        WorkerOutput transport = m_outputs[viewport.id];
        if (transport.surface is not { } surface)
        {
            return false;
        }
        if (TopLevel.GetTopLevel(viewport) is not Window host || CaptureInput(viewport) is not { } input)
        {
            HideOutput(viewport.id);
            return false;
        }
        var output = new PresentationOutputAddress(session.sessionID, viewport.id);
        long generation = session.generation;
        PresentationViewportSlot? slot = transport.slot?.current?.output == output ? transport.slot : null;

        // Only the pixels survive handoff. Input and output receipts require a fresh install.
        bool handoff = slot?.current is { visible: true } installed && installed.workerGeneration < generation
                       && installed.windowID == input.viewportID && transport.CanRetainImage(viewport);

        // A resize or reveal can precede the next size receipt. Only an already
        // installed generation may move its last completed image in the meantime.
        bool ready = session.PresentedSize(viewport.id).HasValue;
        if (output.sessionID == Guid.Empty || generation <= 0 || !ready && slot?.current?.workerGeneration != generation)
        {
            if (handoff)
            {
                retainingImage = true;
                return false;
            }
            if (transport.slot is not null && slot?.current?.workerGeneration != generation)
            {
                transport.Hide();
                if (!surface.usesComposition)
                {
                    surface.Hide();
                }
            }
            return false;
        }
        // A pending resize keeps the installed image's keyboard focus. A reveal or
        // a different window still needs a size receipt before it can acquire input.
        bool retainsFocus = slot?.current is { visible: true, focused: true } previous
                            && previous.windowID == input.viewportID && input.focused;
        bool acceptsInput = !inputBlocked && (ready || retainsFocus);
        var attachment = new PresentationViewportAttachment(
            output,
            generation,
            input.viewportID,
            input.origin,
            input.size,
            host.RenderScaling,
            true,
            acceptsInput && input.focused
        );
        slot ??= new PresentationViewportSlot(output);
        AvaloniaViewportComposition? composition = null;
        if (surface.usesComposition)
        {
            if (ElementComposition.GetElementVisual(viewport.imageHost) is not { } root)
            {
                return false;
            }
            composition = transport.PrepareComposition(viewport, root, output.sessionID);
        }
        bool hostChanged = composition != transport.installedComposition;
        bool layoutUnchanged = !hostChanged && slot.current == attachment;
        if (!slot.Present(attachment, session.acknowledgedFrame, Install, requireInstall: hostChanged)
            || layoutUnchanged && !surface.Refresh()
        ) {
            retainingImage = handoff && surface.unavailableReason is null;
            if (!retainingImage)
            {
                composition?.Hide();
            }
            return false;
        }
        transport.slot = slot;
        transport.installedComposition = composition;
        composition?.Show(viewport.imageRegion);
        if (acceptsInput)
        {
            m_inputViewports.Add(viewport);
        }
        return true;

        bool Install(PresentationViewportAttachment layout) => surface.TryPresent(host, layout, composition);
    }

    internal PresentationFrame? GetPresentedFrame(string viewportID) => m_outputs[viewportID].surface?.presentedFrame;

    internal string? GetOutputUnavailableReason(string viewportID)
        => m_outputs.TryGetValue(viewportID, out WorkerOutput? output) ? output.surface?.unavailableReason : null;

    internal void HideOutput(string viewportID)
    {
        if (m_outputs.TryGetValue(viewportID, out WorkerOutput? output))
        {
            output.surface?.Hide();
            output.Hide();
        }
    }

    internal void DetachOutput(string viewportID)
    {
        if (m_outputs.TryGetValue(viewportID, out WorkerOutput? output))
        {
            output.Detach();
        }
    }

    private PresentationViewportInput? CaptureInput(AvaloniaViewport viewport)
    {
        if (TopLevel.GetTopLevel(viewport) is Window host
            && window.TryGetViewportID(host, out uint viewportID)
            && viewport.TranslatePoint(viewport.imageRegion.TopLeft, host) is Point origin
            && viewport.TranslatePoint(viewport.imageRegion.BottomRight, host) is Point end
        ) {
            return new PresentationViewportInput(
                viewport.id,
                viewportID,
                new Vector2((float)origin.X, (float)origin.Y),
                new Vector2((float)(end.X - origin.X), (float)(end.Y - origin.Y)),
                host.IsActive && viewport.IsFocused,
                host.IsActive && viewport.isImageHovered
            );
        }
        return null;
    }

    private static Dictionary<string, WorkerOutput> CreateOutputs(Func<string, AvaloniaWorkerOutput?> createOutput)
    {
        const string GAME = EditorViewportInputs.GAME_VIEW;
        const string SCENE = AvaloniaViewport.SCENE_VIEW_ID;
        var game = new WorkerOutput(createOutput(GAME));
        try
        {
            return new Dictionary<string, WorkerOutput>(StringComparer.Ordinal)
            {
                [GAME] = game,
                [SCENE] = new WorkerOutput(createOutput(SCENE))
            };
        }
        catch
        {
            game.surface?.Dispose();
            throw;
        }
    }

    private sealed class WorkerOutput(AvaloniaWorkerOutput? surface)
    {
        private readonly List<Task> m_retirements = [];
        private AvaloniaViewportComposition? m_composition;
        private AvaloniaViewport? m_viewport;
        private Guid m_sessionID;

        internal AvaloniaWorkerOutput? surface { get; } = surface;
        internal PresentationViewportSlot? slot { get; set; }
        internal AvaloniaViewportComposition? installedComposition { get; set; }

        internal bool CanRetainImage(AvaloniaViewport viewport)
            => m_viewport == viewport && installedComposition is not null && surface?.unavailableReason is null
               && ElementComposition.GetElementVisual(viewport.imageHost)?.Compositor == installedComposition.compositor;

        internal AvaloniaViewportComposition PrepareComposition(
            AvaloniaViewport viewport,
            CompositionVisual root,
            Guid sessionID
        ) {
            m_retirements.RemoveAll(static item => item.IsCompletedSuccessfully);
            if (m_composition is null || m_sessionID != sessionID || m_viewport != viewport || m_composition.compositor != root.Compositor)
            {
                RetireComposition();
                m_viewport = viewport;
                m_sessionID = sessionID;
                m_composition = new AvaloniaViewportComposition(viewport.imageHost, root);
            }
            return m_composition;
        }

        internal void Hide()
        {
            slot?.Hide();
            m_composition?.Hide();
        }

        internal void Detach()
        {
            surface?.Detach();
            slot = null;
            RetireComposition();
        }

        internal async Task RetireAsync()
        {
            Detach();
            if (surface is not null)
            {
                await surface.RetireAsync();
            }
            await Task.WhenAll(m_retirements);
            m_retirements.Clear();
        }

        private void RetireComposition()
        {
            if (m_composition is not null)
            {
                m_retirements.Add(m_composition.RetireAsync());
                m_composition = null;
                installedComposition = null;
                m_viewport = null;
            }
        }
    }
}
