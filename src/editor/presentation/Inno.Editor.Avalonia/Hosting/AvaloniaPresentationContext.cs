using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaPresentationContext(
    AvaloniaPlatformWindow window,
    AvaloniaViewportPresenter presenter,
    AvaloniaGameSurface gameSurface,
    bool raiseSettingsDuringAssetDrag
) : IPresentationContext
{
    private readonly Dictionary<PresentationTextureHandle, PersistentTextureHandle> m_textures = [];
    private readonly List<PresentationViewportInput> m_inputs = new(2);
    private readonly HashSet<AvaloniaPreviewControl> m_previews = [];
    private AvaloniaViewport? m_currentViewport;
    private PresentationViewportSlot? m_game;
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
        m_inputs.Clear();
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
        if (CaptureInput(viewport) is { } input)
        {
            m_inputs.Add(input);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<PresentationViewportInput> CaptureViewportInput() => m_inputs;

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
        DetachGame();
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
        DetachGame();
        gameSurface.Dispose();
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

    internal void DetachViewport(AvaloniaViewport viewport) => presenter.Release(viewport);

    internal void AttachPreview(AvaloniaPreviewControl preview) => m_previews.Add(preview);

    internal void DetachPreview(AvaloniaPreviewControl preview) => m_previews.Remove(preview);

    internal bool PresentGame(
        AvaloniaViewport viewport,
        AvaloniaViewportSession session,
        bool inputBlocked
    ) {
        if (TopLevel.GetTopLevel(viewport) is not Window host || CaptureInput(viewport) is not { } input)
        {
            HideGame();
            return false;
        }
        Guid sessionID = session.sessionID;
        long generation = session.generation;
        PresentationViewportSlot? slot = m_game?.current?.sessionID == sessionID ? m_game : null;

        // A resize or reveal can precede the next size receipt. Only an already
        // installed generation may move its last completed image in the meantime.
        bool ready = session.presentedSize.HasValue;
        if (sessionID == Guid.Empty || generation <= 0 || !ready && slot?.current?.generation != generation)
        {
            if (slot is null)
            {
                HideGame();
            }
            gameSurface.Refresh();
            return false;
        }
        // A pending resize keeps the installed image's keyboard focus. A reveal or
        // a different window still needs a size receipt before it can acquire input.
        bool retainsFocus = slot?.current is { visible: true, focused: true } previous
                            && previous.viewportID == input.viewportID && input.focused;
        bool acceptsInput = !inputBlocked && (ready || retainsFocus);
        var attachment = new PresentationViewportAttachment(
            sessionID,
            generation,
            input.viewportID,
            input.origin,
            input.size,
            host.RenderScaling,
            true,
            acceptsInput && input.focused
        );
        slot ??= new PresentationViewportSlot(sessionID);
        bool refresh = slot.current == attachment;
        if (!slot.Present(attachment, session.acknowledgedFrame, Install))
        {
            return false;
        }
        m_game = slot;
        if (refresh)
        {
            gameSurface.Refresh();
        }
        if (acceptsInput)
        {
            m_inputs.Add(input);
        }
        return true;

        void Install(PresentationViewportAttachment layout) => gameSurface.Present(host, layout);
    }

    internal void HideGame()
    {
        if (m_game?.current is { visible: true })
        {
            gameSurface.Hide();
            m_game.Hide();
        }
    }

    internal void DetachGame()
    {
        // A frame can own a pending surface before the first worker receipt.
        gameSurface.Detach();
        m_game = null;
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
}
