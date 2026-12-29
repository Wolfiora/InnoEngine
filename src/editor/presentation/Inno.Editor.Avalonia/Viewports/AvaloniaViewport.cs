using System;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.References;
using Inno.Runtime;

using EngineColor = Inno.Core.Mathematics.Color;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport : Border
{
    internal const string SCENE_VIEW_ID = "scene-view";
    private const string UNSUPPORTED_PLAY_VIEWPORT = "This platform does not support this Play viewport.";
    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");
    private static readonly EngineColor BACKGROUND = new(0.026f, 0.03f, 0.037f, 1f);
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly string m_viewportID;
    private readonly TextBlock m_status;
    private readonly GizmoOverlay? m_gizmos;
    private Window? m_sceneWindow;
    private Point m_pointer;

    internal AvaloniaViewport(
        IEditorInteractionHost interactions,
        AvaloniaPresentationContext presentation,
        string viewportID
    ) {
        m_interactions = interactions;
        m_presentation = presentation;
        m_viewportID = viewportID;
        bool isScene = viewportID == SCENE_VIEW_ID;
        Background = isScene ? Brushes.Transparent : Brushes.Black;
        ClipToBounds = true;
        Focusable = true;
        m_status = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Text = "Preparing viewport…"
        };
        if (!isScene)
        {
            m_status.Foreground = Brushes.White;
            this.imageHost = this;
            Child = m_status;
            return;
        }
        this.imageHost = new Border { IsHitTestVisible = false };
        m_gizmos = new GizmoOverlay { IsHitTestVisible = false, IsVisible = false };
        m_sceneOverlay = new SceneOverlay { IsHitTestVisible = false };
        m_sceneToolbar = CreateSceneToolbar();
        Child = new Grid { Children = { imageHost, m_gizmos, m_sceneOverlay, m_status, m_sceneToolbar } };
    }

    internal Control imageHost { get; }
    internal Rect imageRegion { get; private set; }
    internal string id => m_viewportID;
    internal bool isImageHovered => IsPointerOver && imageRegion.Contains(m_pointer);

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        if (m_viewportID == SCENE_VIEW_ID && TopLevel.GetTopLevel(this) is Window host)
        {
            m_sceneWindow = host;
            host.Deactivated += OnSceneWindowDeactivated;
            if (m_interactions.TryGetModule(out IEditorPlayMode? playMode) && playMode is not null)
            {
                m_scenePlaySubscription = playMode.ListenStateChanges(OnScenePlayStateChanged);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        m_scenePlaySubscription?.Dispose();
        m_scenePlaySubscription = null;
        if (m_sceneWindow is { } host)
        {
            host.Deactivated -= OnSceneWindowDeactivated;
            m_sceneWindow = null;
        }
        _ = m_interactions.TryGetModule(out AvaloniaViewportSession? session);
        HideOutput(session);
        CloseSceneMode();
        ReleaseImage();
        base.OnDetachedFromVisualTree(args);
    }

    internal void Advance(float deltaTime)
    {
        _ = m_interactions.TryGetModule(out AvaloniaViewportSession? session);
        bool game = m_viewportID == EditorViewportInputs.GAME_VIEW;
        if (
            !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } topLevel
            || topLevel.WindowState == WindowState.Minimized || Bounds.Width < 1 || Bounds.Height < 1
            || this.TranslatePoint(default, topLevel) is not Point origin
            || this.TranslatePoint(new Point(1, 0), topLevel) is not Point unit
            || !m_interactions.TryGetModule(out EditorRenderingModule? rendering) || rendering is null
            || !m_interactions.TryGetModule(out IEditorGameScenePresentation? scenes) || scenes is null
        ) {
            HideOutput(session);
            return;
        }
        double scale = topLevel.RenderScaling * (unit.X - origin.X);
        int width = checked((int)Math.Ceiling(Bounds.Width * scale));
        int height = checked((int)Math.Ceiling(Bounds.Height * scale));
        GamePresentationViewport region = game && session is not null
                                          ? session.GetGameViewport(width, height)
                                          : new GamePresentationViewport(0, 0, width, height);
        width = region.width;
        height = region.height;
        imageRegion = new Rect(region.x / scale, region.y / scale, width / scale, height / scale);
        if (session is { playing: true })
        {
            if (m_sceneToolbar is not null)
            {
                m_sceneToolbar.IsVisible = false;
            }
            if (!game && (sceneSession is not null || m_sceneOutputGeneration != 0))
            {
                CloseSceneMode();
                ReleaseSceneOutput();
            }
            if (width <= 0 || height <= 0 || !IsExposed(topLevel, out bool inputBlocked))
            {
                HideOutput(session);
                return;
            }
            m_presentation.DetachViewport(this);
            if (!m_presentation.SupportsOutput(id))
            {
                HideOutput(session);
                session.ReportOutput(id, 0, 0, 0, UNSUPPORTED_PLAY_VIEWPORT);
                ShowStatus(UNSUPPORTED_PLAY_VIEWPORT);
                return;
            }
            session.RequestOutput(id, width, height);
            if (m_presentation.PresentOutput(this, session, inputBlocked, out bool retainingImage))
            {
                RevealImage();
                if (m_presentation.GetPresentedFrame(id) is { } frame)
                {
                    session.ReportOutput(id, checked((ulong)frame.workerGeneration), frame.pixelWidth, frame.pixelHeight);
                }
                else if (session.PresentedSize(id) is { } ready)
                {
                    session.ReportOutput(id, checked((ulong)session.generation), ready.width, ready.height);
                }
                if (!game)
                {
                    SetPlaySceneInput(topLevel.IsActive && !inputBlocked ? (session.sessionID, session.generation) : default);
                }
                return;
            }
            string? unavailable = retainingImage ? null : m_presentation.GetOutputUnavailableReason(id);
            session.ReportOutput(id, 0, 0, 0, unavailable);
            SetPlaySceneInput(default);
            if (retainingImage)
            {
                RevealImage();
                return;
            }
            ShowStatus(unavailable ?? "Waiting for the Play viewport…");
            return;
        }
        SetPlaySceneInput(default);
        if (m_sceneToolbar is not null)
        {
            m_sceneToolbar.IsVisible = true;
        }
        m_presentation.DetachOutput(id);
        EditorSceneViewPlan? plan = null;
        EditorViewportKindID kind = GAME;
        ContentReadScope content = scenes.Capture();
        if (m_viewportID == SCENE_VIEW_ID)
        {
            try
            {
                UpdateSceneMode(scenes, content);
            }
            catch
            {
                content.Dispose();
                throw;
            }
        }
        rendering.SetPresentation(m_viewportID, new EditorViewportPresentation(BACKGROUND, (float)scale));
        rendering.SetContentScope(m_viewportID, content);
        if (m_viewportID == SCENE_VIEW_ID)
        {
            plan = DescribeSceneView(width, height, topLevel.IsActive ? deltaTime : 0f);
            if (plan is null)
            {
                ClearGizmos();
                m_status.Text = "The selected Scene mode is unavailable.";
                m_status.IsVisible = true;
                return;
            }
            kind = new EditorViewportKindID(plan.outputKind);
        }
        if (game && session is not null)
        {
            rendering.SetOutputInput(m_viewportID, session.GetGameInput(width, height));
        }
        if (plan?.contributorPick is { } position)
        {
            if (!plan.showContributorGizmos || !SelectGizmo(new Point(position.x, position.y)))
            {
                rendering.HandlePointer(
                    kind,
                    m_viewportID,
                    width,
                    height,
                    position.x / (float)Bounds.Width,
                    position.y / (float)Bounds.Height,
                    button: 0
                );
            }
        }
        if (!rendering.TrySubmit(kind, m_viewportID, width, height, out EditorViewportOutput output))
        {
            ObserveSceneOutput(0);
            ClearGizmos();
            if (game)
            {
                session?.ReportOutput(id, 0, 0, 0);
            }
            m_status.Text = rendering.GetCompositionError(m_viewportID) ?? "No renderer is available for this viewport.";
            m_status.IsVisible = true;
            return;
        }
        if (!game && m_surface?.error is { } error)
        {
            m_status.Text = error;
            m_status.IsVisible = true;
        }
        if (game)
        {
            session?.ReportOutput(id, output.generation, output.pixelWidth, output.pixelHeight);
        }
        ObserveSceneOutput(output.generation);
        if (output.isReady)
        {
            if (plan?.showContributorGizmos == true)
            {
                UpdateGizmos(rendering, width, height);
            }
            else
            {
                ClearGizmos();
            }
            m_presentation.DrawIn(this, () =>
                rendering.Draw(output, new Vector2((float)imageRegion.Width, (float)imageRegion.Height)));
        }
        else
        {
            ClearGizmos();
        }
    }

    internal void RevealImage() => m_status.IsVisible = false;

    internal void DrawPreview(Action<Vector2> draw)
    {
        imageRegion = new Rect(Bounds.Size);
        m_presentation.DrawIn(this, () => draw(new Vector2((float)Bounds.Width, (float)Bounds.Height)));
    }

    internal void ReleaseImage()
    {
        ClearGizmos();
        m_presentation.DetachViewport(this);
        m_status.Text = "Preparing viewport…";
        m_status.IsVisible = true;
    }

    private bool IsExposed(
        Window host,
        out bool inputBlocked
    ) {
        // Native children have their own stacking order. Suppress them under a docking or modal overlay.
        // Layout and the compositor can round the same edge in opposite directions
        // during a DPI change. Sample inside both edges, even for a tiny viewport.
        double margin = Math.Min(2, Math.Min(imageRegion.Width, imageRegion.Height) / 2);
        Rect inset = imageRegion.Deflate(margin);
        bool blocked = false;
        bool exposed = IsHit(inset.Center) && IsHit(inset.TopLeft) && IsHit(inset.TopRight)
                       && IsHit(inset.BottomLeft) && IsHit(inset.BottomRight);
        // Composed images follow Avalonia clipping and stacking even while hit testing
        // catches up with a splitter drag. Keep drawing but suspend input under overlays.
        inputBlocked = blocked || !exposed;
        return exposed || m_presentation.UsesComposition(id);

        // The transparent splitter grip can overlap a viewport edge after layout rounding.
        // Look through it for presentation only. Pointer routing still owns the full grip.
        bool IsHit(Point point)
            => this.TranslatePoint(point, host) is Point position
               && host.InputHitTest(position, Include) is Visual hit
               && (hit == this || this.IsVisualAncestorOf(hit));

        bool Include(Visual visual)
        {
            // Native popup windows cover the image themselves. Their transparent
            // dismissal layer blocks Play input without obscuring the worker frame.
            if (visual is Border { Child: null, Background: ISolidColorBrush { Color.A: 0 } }
                && visual.GetVisualParent() is VisualLayerManager
            ) {
                blocked = true;
                return false;
            }
            return visual is not GridSplitter splitter || !splitter.Classes.Contains("workbench-region-splitter");
        }
    }

    private void HideOutput(AvaloniaViewportSession? session)
    {
        SetPlaySceneInput(default);
        if (session is not { playing: true })
        {
            m_presentation.DetachOutput(id);
            return;
        }
        m_presentation.HideOutput(id);
        session.RequestOutput(id, 0, 0);
        session.ReportOutput(id, 0, 0, 0);
    }

    private void ShowStatus(string message)
    {
        m_status.Text = message;
        m_status.IsVisible = true;
    }
}
