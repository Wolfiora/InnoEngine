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
    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");
    private static readonly EngineColor BACKGROUND = new(0.026f, 0.03f, 0.037f, 1f);
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly string m_viewportID;
    private readonly TextBlock m_status;
    private readonly GizmoOverlay? m_gizmos;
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
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        if (m_viewportID == EditorViewportInputs.GAME_VIEW)
        {
            _ = m_interactions.TryGetModule(out AvaloniaViewportSession? session);
            HideGame(session);
        }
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
            if (game)
            {
                HideGame(session);
            }
            return;
        }
        double scale = topLevel.RenderScaling * (unit.X - origin.X);
        int width = checked((int)Math.Ceiling(Bounds.Width * scale));
        int height = checked((int)Math.Ceiling(Bounds.Height * scale));
        using IDisposable? presentation = session?.EnterPresentationScope();
        GamePresentationViewport region = game && session is not null
                                          ? session.GetGameViewport(width, height)
                                          : new GamePresentationViewport(0, 0, width, height);
        width = region.width;
        height = region.height;
        imageRegion = new Rect(region.x / scale, region.y / scale, width / scale, height / scale);
        if (game && session is { playing: true })
        {
            if (width <= 0 || height <= 0 || !IsExposed(topLevel, out bool inputBlocked))
            {
                HideGame(session);
                return;
            }
            m_presentation.DetachViewport(this);
            session.RequestGameOutput(width, height);
            if (m_presentation.PresentGame(this, session, inputBlocked))
            {
                RevealImage();
                if (session.presentedSize is { } ready)
                {
                    session.ReportGameOutput(checked((ulong)session.generation), ready.width, ready.height);
                    return;
                }
            }
            session.ReportGameOutput(0, 0, 0);
            return;
        }
        if (game)
        {
            m_presentation.DetachGame();
        }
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
                session?.ReportGameOutput(0, 0, 0);
            }
            m_status.Text = rendering.GetCompositionError(m_viewportID) ?? "No renderer is available for this viewport.";
            m_status.IsVisible = true;
            return;
        }
        if (game)
        {
            session?.ReportGameOutput(output.generation, output.pixelWidth, output.pixelHeight);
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
        inputBlocked = blocked;
        return exposed;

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

    private void HideGame(AvaloniaViewportSession? session)
    {
        if (session is not { playing: true })
        {
            m_presentation.DetachGame();
            return;
        }
        m_presentation.HideGame();
        session.RequestGameOutput(0, 0);
        session.ReportGameOutput(0, 0, 0);
    }
}
