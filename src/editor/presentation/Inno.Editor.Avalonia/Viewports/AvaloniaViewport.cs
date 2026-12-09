using System;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Runtime;

using EngineColor = Inno.Core.Mathematics.Color;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport : Border
{
    internal const string SCENE_VIEW_ID = "scene-view";
    private static readonly EditorViewportKindID SCENE = new("inno.editor.viewport.scene");
    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");
    private static readonly EngineColor BACKGROUND = new(0.026f, 0.03f, 0.037f, 1f);
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly string m_viewportID;
    private readonly EditorViewportKindID m_kind;
    private readonly TextBlock m_status;
    private readonly GizmoOverlay? m_gizmos;
    private Point? m_pick;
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
        m_kind = isScene ? SCENE : GAME;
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
        Child = new Grid { Children = { imageHost, m_gizmos, m_status } };
    }

    internal Control imageHost { get; }
    internal Rect imageRegion { get; private set; }
    internal string id => m_viewportID;
    internal bool isImageHovered => IsPointerOver && imageRegion.Contains(m_pointer);

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        CancelInteraction();
        ReleaseImage();
        base.OnDetachedFromVisualTree(args);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        m_pointer = args.GetPosition(this);
        if (m_viewportID != SCENE_VIEW_ID && !isImageHovered)
        {
            return;
        }
        Focus();
        if (m_viewportID != SCENE_VIEW_ID)
        {
            return;
        }
        if (BeginNavigation(args))
        {
            return;
        }
        if (
            args.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && (args.KeyModifiers & KeyModifiers.Alt) == 0
            && Bounds.Width >= 1 && Bounds.Height >= 1
        ) {
            Point point = args.GetPosition(this);
            m_pick = new Point(point.X / Bounds.Width, point.Y / Bounds.Height);
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerEntered(PointerEventArgs args)
    {
        base.OnPointerEntered(args);
        m_pointer = args.GetPosition(this);
    }

    internal void Advance(float deltaTime)
    {
        if (
            !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Window { IsVisible: true } topLevel
            || Bounds.Width < 1 || Bounds.Height < 1
            || !m_interactions.TryGetModule(out EditorRenderingModule? rendering) || rendering is null
            || !m_interactions.TryGetModule(out IEditorGameScenePresentation? scenes) || scenes is null
        ) {
            return;
        }
        double scale = topLevel.RenderScaling;
        int width = checked((int)Math.Ceiling(Bounds.Width * scale));
        int height = checked((int)Math.Ceiling(Bounds.Height * scale));
        _ = m_interactions.TryGetModule(out AvaloniaViewportSession? session);
        using IDisposable? presentation = session?.EnterPresentationScope();
        bool game = m_viewportID == EditorViewportInputs.GAME_VIEW;
        GamePresentationViewport region = game && session is not null
                                          ? session.GetGameViewport(width, height)
                                          : new GamePresentationViewport(0, 0, width, height);
        width = region.width;
        height = region.height;
        imageRegion = new Rect(region.x / scale, region.y / scale, width / scale, height / scale);
        rendering.SetPresentation(m_viewportID, new EditorViewportPresentation(BACKGROUND, (float)scale));
        rendering.SetContentScope(m_viewportID, scenes.Capture());
        if (!game)
        {
            AdvanceNavigation(rendering, width, height, deltaTime, topLevel.IsActive);
        }
        if (game && session is not null)
        {
            rendering.SetOutputInput(m_viewportID, session.GetGameInput(width, height));
        }
        if (m_pick is Point position)
        {
            m_pick = null;
            if (!SelectGizmo(new Point(position.X * Bounds.Width, position.Y * Bounds.Height)))
            {
                rendering.HandlePointer(m_kind, m_viewportID, width, height, (float)position.X, (float)position.Y, button: 0);
            }
        }
        if (!rendering.TrySubmit(m_kind, m_viewportID, width, height, out EditorViewportOutput output))
        {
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
        if (output.isReady)
        {
            UpdateGizmos(rendering, width, height);
            m_presentation.DrawIn(this, () =>
                rendering.Draw(output, new Vector2((float)imageRegion.Width, (float)imageRegion.Height)));
        }
        else
        {
            ClearGizmos();
        }
    }

    internal void RevealImage()
    {
        m_status.IsVisible = false;
        if (m_gizmos is not null)
        {
            m_gizmos.IsVisible = true;
        }
    }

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
}
