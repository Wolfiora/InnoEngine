using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.References;

using EngineVector2 = Inno.Core.Mathematics.Vector2;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport
{
    private readonly HashSet<PhysicalKey> m_pressedSceneKeys = [];
    private readonly StackPanel? m_sceneToolbar;
    private readonly SceneOverlay? m_sceneOverlay;
    private EditorSceneViewportSession? m_scene;
    private IPointer? m_scenePointer;
    private string? m_sceneModeID;
    private string? m_sceneToolID;
    private bool m_sceneSelectorsReady;
    private ulong m_sceneOutputGeneration;
    private IDisposable? m_scenePlaySubscription;
    private (Guid sessionID, long generation) m_playSceneInput;
    private Point m_playDragPosition;
    private EditorSceneCommand[] m_commands = [];
    private StackPanel? m_commandBar;

    /// <inheritdoc/>
    protected override void OnPointerEntered(PointerEventArgs args)
    {
        base.OnPointerEntered(args);
        DispatchPointer(args, EditorSceneInputPhase.Enter);
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs args)
    {
        base.OnPointerExited(args);
        DispatchPointer(args, EditorSceneInputPhase.Leave);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        DispatchPointer(args, EditorSceneInputPhase.Down);
        if (m_viewportID != SCENE_VIEW_ID && isImageHovered)
        {
            Focus();
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs args)
    {
        base.OnPointerMoved(args);
        EditorSceneInputPhase phase = m_scenePointer is not null || ReadButtons(args.GetCurrentPoint(this).Properties) != 0
                                      ? EditorSceneInputPhase.Move
                                      : EditorSceneInputPhase.Hover;
        DispatchPointer(args, phase);
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs args)
    {
        base.OnPointerReleased(args);
        DispatchPointer(args, EditorSceneInputPhase.Up);
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs args)
    {
        base.OnPointerWheelChanged(args);
        DispatchPointer(args, EditorSceneInputPhase.Wheel, new EngineVector2((float)args.Delta.X, (float)args.Delta.Y));
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs args)
    {
        base.OnPointerCaptureLost(args);
        if (ReferenceEquals(args.Pointer, m_scenePointer))
        {
            m_scenePointer = null;
            CancelInteraction(EditorSceneCancelReason.CaptureLost);
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        DispatchKey(args, EditorSceneInputPhase.KeyDown);
    }

    /// <inheritdoc/>
    protected override void OnKeyUp(KeyEventArgs args)
    {
        base.OnKeyUp(args);
        DispatchKey(args, EditorSceneInputPhase.KeyUp);
    }

    /// <inheritdoc/>
    protected override void OnLostFocus(FocusChangedEventArgs args)
    {
        base.OnLostFocus(args);
        CancelInteraction();
    }

    internal void CancelInteraction(EditorSceneCancelReason reason = EditorSceneCancelReason.FocusLost)
    {
        m_pressedSceneKeys.Clear();
        m_scene?.Cancel(reason);
        CancelPick();
        ReleasePointer();
    }

    private void OnSceneWindowDeactivated(
        object? sender,
        EventArgs args
    ) {
        SetPlaySceneInput(default);
        CancelInteraction();
    }

    private void OnScenePlayStateChanged(EditorPlayModeState state)
    {
        if (state != EditorPlayModeState.Playing)
        {
            SetPlaySceneInput(default);
        }
    }

    private void UpdateSceneMode(
        IEditorGameScenePresentation scenes,
        ContentReadScope content
    ) {
        if (m_scene is null)
        {
            m_scene = new EditorSceneViewportSession(m_viewportID, m_interactions);
            m_scene.interactionCancelled += OnSceneInteractionCancelled;
            m_scene.modeRetired += ReleaseSceneOutput;
        }
        bool hadMode = m_scene.hasMode;
        string? previous = m_sceneModeID;
        m_sceneModeID = m_interactions.UpdateSceneMode(
            m_scene,
            content.activeContent,
            type => scenes.ContainsActiveSceneComponent(content, type)
        );
        if (previous != m_sceneModeID)
        {
            m_sceneToolID = null;
        }
        if ((!hadMode || !m_sceneSelectorsReady) && m_sceneToolID is not null && m_sceneModeID is not null)
        {
            _ = m_interactions.OpenSceneTool(m_scene, m_sceneToolID);
        }
        if (!m_sceneSelectorsReady || hadMode != m_scene.hasMode || previous != m_sceneModeID)
        {
            PopulateSelectors();
            m_sceneSelectorsReady = true;
        }
    }

    private EditorSceneViewPlan? DescribeSceneView(
        int width,
        int height,
        float deltaTime
    ) {
        EditorSceneViewPlan? plan = m_scene?.DescribeView(
            new EditorSceneViewSample(
                new EngineVector2((float)Bounds.Width, (float)Bounds.Height),
                width,
                height,
                deltaTime
            )
        );
        m_sceneOverlay?.SetLines(plan?.overlay ?? []);
        SetCommands(plan?.commands ?? []);
        return plan;
    }

    private void ObserveSceneOutput(ulong generation)
    {
        if (m_scene is null || m_sceneOutputGeneration == generation)
        {
            return;
        }
        if (m_sceneOutputGeneration != 0)
        {
            CancelInteraction(EditorSceneCancelReason.PreviewRetired);
        }
        m_sceneOutputGeneration = generation;
    }

    private void CloseSceneMode()
    {
        m_scene?.Dispose();
        m_scene = null;
        m_sceneSelectorsReady = false;
        OnSceneInteractionCancelled();
    }

    private void OnSceneInteractionCancelled()
    {
        m_pressedSceneKeys.Clear();
        ReleasePointer();
    }

    private void ReleaseSceneOutput()
    {
        m_sceneSelectorsReady = false;
        m_sceneOutputGeneration = 0;
        m_sceneOverlay?.SetLines([]);
        SetCommands([]);
        ReleaseImage();
        if (m_viewportID == SCENE_VIEW_ID
            && m_interactions.TryGetModule(out EditorRenderingModule? rendering) && rendering is not null
        ) {
            rendering.Release(m_viewportID);
        }
    }

    private void DispatchPointer(
        PointerEventArgs args,
        EditorSceneInputPhase phase,
        EngineVector2 wheel = default
    ) {
        m_pointer = args.GetPosition(this);
        if (args.Handled)
        {
            return;
        }
        if (m_playSceneInput != default)
        {
            if (GetPlaySceneSession() is { } session)
            {
                DispatchPlayScenePointer(args, phase, wheel, session);
            }
            return;
        }
        if (m_scene is null)
        {
            return;
        }
        if (
            m_scenePointer is null && m_sceneToolbar is not null && args.Source is Visual source
            && (ReferenceEquals(source, m_sceneToolbar) || m_sceneToolbar.IsVisualAncestorOf(source))
        ) {
            return;
        }
        PointerPointProperties properties = args.GetCurrentPoint(this).Properties;
        var input = new EditorSceneInput(
            phase,
            new EngineVector2((float)m_pointer.X, (float)m_pointer.Y),
            args.Pointer.Id,
            args.Pointer.Type switch
            {
                PointerType.Pen => EditorScenePointerDevice.Pen,
                PointerType.Touch => EditorScenePointerDevice.Touch,
                _ => EditorScenePointerDevice.Mouse
            },
            AvaloniaWindowInput.GetButton(properties.PointerUpdateKind),
            ReadButtons(properties),
            wheel,
            modifiers: AvaloniaWindowInput.GetModifiers(args.KeyModifiers)
        );
        EditorSceneInputResult result = m_scene.HandleInput(input);
        if (result.focus)
        {
            Focus();
        }
        if (result.capture)
        {
            m_scenePointer = args.Pointer;
            args.Pointer.Capture(this);
            if (!ReferenceEquals(args.Pointer.Captured, this))
            {
                CancelInteraction(EditorSceneCancelReason.CaptureLost);
            }
        }
        if (result.release)
        {
            ReleasePointer();
        }
        args.Handled |= result.handled;
    }

    private void DispatchKey(
        KeyEventArgs args,
        EditorSceneInputPhase phase
    ) {
        if (args.Handled || !IsFocused)
        {
            return;
        }
        if (m_playSceneInput != default)
        {
            if (phase == EditorSceneInputPhase.KeyDown && args.KeyModifiers == KeyModifiers.None
                && GetPlaySceneSession() is { } session
            ) {
                if (args.PhysicalKey == PhysicalKey.Escape)
                {
                    CancelInteraction();
                    args.Handled = true;
                    return;
                }
                if (args.PhysicalKey == PhysicalKey.F
                    && m_interactions.selection.Capture().primaryReference is { } focus
                    && m_interactions.TryGetModule(out SceneQueries? queries)
                    && queries?.FindHierarchyTarget(focus) is not null
                ) {
                    CancelPick();
                    session.NavigateScene(0f, 0f, 0f, focus: focus);
                    args.Handled = true;
                    return;
                }
                const float PAN_STEP = 0.05f;
                Vector pan = args.PhysicalKey switch
                {
                    PhysicalKey.ArrowLeft => new Vector(PAN_STEP, 0),
                    PhysicalKey.ArrowRight => new Vector(-PAN_STEP, 0),
                    PhysicalKey.ArrowUp => new Vector(0, PAN_STEP),
                    PhysicalKey.ArrowDown => new Vector(0, -PAN_STEP),
                    _ => default
                };
                if (pan != default)
                {
                    CancelPick();
                    session.NavigateScene((float)pan.X, (float)pan.Y, 0f);
                    args.Handled = true;
                }
            }
            return;
        }
        if (m_scene is null)
        {
            return;
        }
        KeyCode key = AvaloniaWindowInput.GetPhysicalKey(args.PhysicalKey);
        bool repeat = false;
        if (phase == EditorSceneInputPhase.KeyDown)
        {
            repeat = !m_pressedSceneKeys.Add(args.PhysicalKey);
        }
        else
        {
            _ = m_pressedSceneKeys.Remove(args.PhysicalKey);
        }
        EditorSceneInputResult result = m_scene.HandleInput(
            new EditorSceneInput(
                phase,
                key: key,
                modifiers: AvaloniaWindowInput.GetModifiers(args.KeyModifiers),
                repeat: repeat
            )
        );
        if (result.release)
        {
            ReleasePointer();
        }
        args.Handled |= result.handled;
    }

    private void ReleasePointer()
    {
        IPointer? pointer = m_scenePointer;
        m_scenePointer = null;
        if (pointer?.Captured == this)
        {
            pointer.Capture(null);
        }
    }

    private AvaloniaViewportSession? GetPlaySceneSession()
    {
        if (m_sceneWindow is { IsActive: true } && m_interactions.TryGetModule(out AvaloniaViewportSession? session)
            && session is { playing: true } && (session.sessionID, session.generation) == m_playSceneInput
        ) {
            return session;
        }
        SetPlaySceneInput(default);
        return null;
    }

    private void SetPlaySceneInput((Guid sessionID, long generation) identity)
    {
        if (m_playSceneInput == identity)
        {
            if (identity != default)
            {
                UpdatePick();
            }
            return;
        }
        CancelPick();
        ClearHandleInterest();
        m_playSceneInput = identity;
        ReleasePointer();
    }

    private void DispatchPlayScenePointer(
        PointerEventArgs args,
        EditorSceneInputPhase phase,
        EngineVector2 wheel,
        AvaloniaViewportSession session
    ) {
        PointerPointProperties buttons = args.GetCurrentPoint(this).Properties;
        if (phase == EditorSceneInputPhase.Down && imageRegion.Contains(m_pointer))
        {
            Focus();
            CancelPick();
            if (buttons.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed && !args.KeyModifiers.HasFlag(KeyModifiers.Alt))
            {
                if (m_presentation.GetPresentedFrame(id) is { } frame && imageRegion.Width > 0 && imageRegion.Height > 0
                    && m_interactions.TryGetModule(out SceneQueries? queries) && queries is not null
                ) {
                    if (session.paused && m_scenePointer is null)
                    {
                        m_scenePointer = args.Pointer;
                        args.Pointer.Capture(this);
                        m_handleDown = ReferenceEquals(args.Pointer.Captured, this);
                        if (!m_handleDown)
                        {
                            ReleasePointer();
                        }
                        m_handleStart = m_pointer;
                        m_handleRegion = imageRegion;
                        m_handleEpoch = frame.resourceEpoch;
                    }
                    m_pickSelectionVersion = m_interactions.selection.version;
                    m_pick = queries.PickSceneAsync(
                        frame.output.sessionID,
                        frame.workerGeneration,
                        frame.output.viewportID,
                        frame.resourceEpoch,
                        frame.sequence,
                        (float)((m_pointer.X - imageRegion.X) / imageRegion.Width),
                        (float)((m_pointer.Y - imageRegion.Y) / imageRegion.Height)
                    ).AsTask();
                }
            }
            else if (buttons.PointerUpdateKind is PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.LeftButtonPressed)
            {
                m_scenePointer = args.Pointer;
                args.Pointer.Capture(this);
                if (ReferenceEquals(args.Pointer.Captured, this))
                {
                    m_playDragPosition = m_pointer;
                }
                else
                {
                    ReleasePointer();
                }
            }
            args.Handled = true;
        }
        else if (m_handleDown && ReferenceEquals(args.Pointer, m_scenePointer))
        {
            if (phase == EditorSceneInputPhase.Up && buttons.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased)
            {
                FinishHandle(session);
            }
            else if (!IsFocused || !session.paused)
            {
                CancelInteraction();
            }
            // A captured move can report the released button before the matching Up event.
            else if (buttons.IsLeftButtonPressed && m_handle is not null)
            {
                m_sceneOverlay?.ShowDrag(m_handleStart, m_pointer);
            }
            args.Handled = true;
        }
        else if (phase == EditorSceneInputPhase.Move && ReferenceEquals(args.Pointer, m_scenePointer))
        {
            if ((!buttons.IsMiddleButtonPressed && !buttons.IsLeftButtonPressed) || !IsFocused || imageRegion.Height <= 0)
            {
                ReleasePointer();
                return;
            }
            Vector delta = m_pointer - m_playDragPosition;
            m_playDragPosition = m_pointer;
            session.NavigateScene((float)(delta.X / imageRegion.Height), (float)(delta.Y / imageRegion.Height), 0f);
            args.Handled = true;
        }
        else if (phase == EditorSceneInputPhase.Up && ReferenceEquals(args.Pointer, m_scenePointer) && !buttons.IsMiddleButtonPressed)
        {
            ReleasePointer();
            args.Handled = true;
        }
        else if (phase == EditorSceneInputPhase.Wheel && imageRegion.Contains(m_pointer)
                 && imageRegion.Width > 0 && imageRegion.Height > 0
        ) {
            CancelPick();
            session.NavigateScene(
                0f,
                0f,
                wheel.y,
                (float)((m_pointer.X - imageRegion.X) / imageRegion.Width),
                (float)((m_pointer.Y - imageRegion.Y) / imageRegion.Height)
            );
            args.Handled = true;
        }
    }

    private StackPanel CreateSceneToolbar()
    {
        m_commandBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Spacing = 4,
            Margin = new Thickness(6),
            Children = { m_commandBar }
        };
    }

    private void PopulateSelectors()
    {
        if (m_sceneToolbar is null || m_scene is null)
        {
            return;
        }
        m_sceneToolbar.Children.Clear();
        var modes = new ComboBox();
        foreach (EditorSceneModeAttribute mode in m_interactions.GetSceneModes())
        {
            var item = new ComboBoxItem { Content = mode.label, Tag = mode.id };
            modes.Items.Add(item);
            if (mode.id == m_sceneModeID)
            {
                modes.SelectedItem = item;
            }
        }
        modes.PlaceholderText = "Scene mode";
        modes.SelectionChanged += (
            _,
            _
        ) => SelectMode(modes);
        m_sceneToolbar.Children.Add(modes);

        IReadOnlyList<EditorSceneToolAttribute> compatible = m_sceneModeID is { } modeID ? m_interactions.GetSceneTools(modeID) : [];
        if (compatible.Count != 0)
        {
            var tools = new ComboBox();
            var none = new ComboBoxItem { Content = "No tool" };
            tools.Items.Add(none);
            tools.SelectedItem = none;
            foreach (EditorSceneToolAttribute tool in compatible)
            {
                var item = new ComboBoxItem { Content = tool.label, Tag = tool.id };
                tools.Items.Add(item);
                if (tool.id == m_sceneToolID)
                {
                    tools.SelectedItem = item;
                }
            }
            tools.SelectionChanged += (
                _,
                _
            ) => SelectTool(tools);
            m_sceneToolbar.Children.Add(tools);
        }
        if (m_commandBar is not null)
        {
            m_sceneToolbar.Children.Add(m_commandBar);
        }
    }

    private void SelectMode(ComboBox selector)
    {
        if (m_scene is not null && selector.SelectedItem is ComboBoxItem { Tag: string id }
            && id != m_sceneModeID && m_interactions.SelectSceneMode(m_scene, id)
        ) {
            m_sceneModeID = id;
            m_sceneToolID = null;
            PopulateSelectors();
        }
    }

    private void SelectTool(ComboBox selector)
    {
        string? id = (selector.SelectedItem as ComboBoxItem)?.Tag as string;
        if (m_scene is not null && id != m_sceneToolID && m_interactions.OpenSceneTool(m_scene, id))
        {
            m_sceneToolID = id;
        }
    }

    private void SetCommands(IReadOnlyList<EditorSceneCommand> commands)
    {
        if (m_commandBar is null || commands.SequenceEqual(m_commands))
        {
            return;
        }
        m_commands = commands.ToArray();
        m_commandBar.Children.Clear();
        foreach (EditorSceneCommand command in m_commands)
        {
            var button = new Button { Content = command.label };
            button.Click += (
                _,
                _
            ) => m_interactions.Execute(command.request);
            m_commandBar.Children.Add(button);
        }
    }

    private static EditorScenePointerButtons ReadButtons(PointerPointProperties properties)
    {
        EditorScenePointerButtons buttons = EditorScenePointerButtons.None;
        if (properties.IsLeftButtonPressed) buttons |= EditorScenePointerButtons.Left;
        if (properties.IsRightButtonPressed) buttons |= EditorScenePointerButtons.Right;
        if (properties.IsMiddleButtonPressed) buttons |= EditorScenePointerButtons.Middle;
        if (properties.IsXButton1Pressed) buttons |= EditorScenePointerButtons.XButton1;
        if (properties.IsXButton2Pressed) buttons |= EditorScenePointerButtons.XButton2;
        return buttons;
    }

    private sealed class SceneOverlay : Control
    {
        private IReadOnlyList<EditorSceneOverlayLine> m_lines = [];
        private (Point start, Point end)? m_drag;

        /// <inheritdoc/>
        public override void Render(DrawingContext context)
        {
            if (m_drag is { } drag)
            {
                var pen = new Pen(Brushes.Gold, 2);
                context.DrawLine(pen, drag.start, drag.end);
                context.DrawEllipse(null, pen, drag.end, 5, 5);
            }
            foreach (EditorSceneOverlayLine line in m_lines)
            {
                Color color = Color.FromArgb(
                    ToByte(line.color.a),
                    ToByte(line.color.r),
                    ToByte(line.color.g),
                    ToByte(line.color.b)
                );
                context.DrawLine(
                    new Pen(new SolidColorBrush(color)),
                    new Point(line.from.x, line.from.y),
                    new Point(line.to.x, line.to.y)
                );
            }
        }

        internal void ShowDrag(
            Point start,
            Point end
        ) {
            m_drag = start == end ? null : (start, end);
            InvalidateVisual();
        }

        internal void SetLines(IReadOnlyList<EditorSceneOverlayLine> lines)
        {
            if (lines.Count == 0 && m_lines.Count == 0)
            {
                return;
            }
            m_lines = lines;
            InvalidateVisual();
        }

        private static byte ToByte(float channel) => (byte)(Math.Clamp(channel, 0f, 1f) * byte.MaxValue);
    }
}
