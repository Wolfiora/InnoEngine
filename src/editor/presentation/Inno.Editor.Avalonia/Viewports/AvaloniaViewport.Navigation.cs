using System.Collections.Generic;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

using EngineVector3 = Inno.Core.Mathematics.Vector3;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport
{
    private readonly HashSet<PhysicalKey> m_navigationKeys = [];
    private EditorViewportNavigationCapabilities m_capabilities;
    private EditorViewportNavigationMode m_dragMode;
    private PointerUpdateKind m_dragButton;
    private IPointer? m_capturedPointer;
    private Point m_dragPosition;
    private Vector2 m_dragDelta;
    private Point m_zoomPosition;
    private float m_wheel;
    private bool m_frameSelection;

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs args)
    {
        base.OnPointerMoved(args);
        m_pointer = args.GetPosition(this);
        if (args.Pointer == m_capturedPointer)
        {
            m_dragDelta += new Vector2((float)(m_pointer.X - m_dragPosition.X), (float)(m_pointer.Y - m_dragPosition.Y));
            m_dragPosition = m_pointer;
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs args)
    {
        base.OnPointerReleased(args);
        if (args.Pointer != m_capturedPointer)
        {
            return;
        }
        PointerPointProperties buttons = args.GetCurrentPoint(this).Properties;
        bool down = m_dragButton switch
        {
            PointerUpdateKind.LeftButtonPressed => buttons.IsLeftButtonPressed,
            PointerUpdateKind.MiddleButtonPressed => buttons.IsMiddleButtonPressed,
            _ => buttons.IsRightButtonPressed
        };
        if (!down)
        {
            ReleaseNavigationPointer();
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs args)
    {
        base.OnPointerCaptureLost(args);
        if (args.Pointer == m_capturedPointer)
        {
            m_capturedPointer = null;
            m_dragDelta = default;
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs args)
    {
        base.OnPointerWheelChanged(args);
        if (m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom))
        {
            m_zoomPosition = args.GetPosition(this);
            m_wheel += (float)args.Delta.Y;
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (m_viewportID != SCENE_VIEW_ID)
        {
            return;
        }
        if (args.PhysicalKey == PhysicalKey.Escape && m_capturedPointer is not null)
        {
            ReleaseNavigationPointer();
            m_dragDelta = default;
            args.Handled = true;
        }
        if (m_navigationKeys.Add(args.PhysicalKey) && args.PhysicalKey == PhysicalKey.F
            && args.KeyModifiers == KeyModifiers.None
        ) {
            m_frameSelection = true;
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyUp(KeyEventArgs args)
    {
        base.OnKeyUp(args);
        m_navigationKeys.Remove(args.PhysicalKey);
    }

    /// <inheritdoc/>
    protected override void OnLostFocus(FocusChangedEventArgs args)
    {
        base.OnLostFocus(args);
        CancelInteraction();
    }

    internal void CancelInteraction()
    {
        ResetNavigationInput();
        m_pick = null;
    }

    private void ResetNavigationInput()
    {
        ReleaseNavigationPointer();
        m_navigationKeys.Clear();
        m_dragDelta = default;
        m_wheel = 0f;
        m_frameSelection = false;
    }

    private void AdvanceNavigation(
        EditorRenderingModule rendering,
        int width,
        int height,
        float deltaTime,
        bool active
    ) {
        _ = rendering.TryConfigureNavigation(m_kind, m_viewportID, width, height, out EditorViewportNavigationProfile profile);
        EditorViewportNavigationState navigation = rendering.GetNavigationState(m_viewportID);
        m_capabilities = navigation.isInitialized ? profile.capabilities : EditorViewportNavigationCapabilities.None;
        if (!active)
        {
            CancelInteraction();
            return;
        }
        if (m_capabilities == EditorViewportNavigationCapabilities.None)
        {
            ResetNavigationInput();
            return;
        }
        if (!profile.Supports(navigation.mode))
        {
            navigation.mode = profile.defaultMode;
        }
        if ((m_capturedPointer is not null || m_dragDelta != Vector2.Zero)
            && (m_dragMode == EditorViewportNavigationMode.Planar
                ? m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan)
                : profile.Supports(m_dragMode))
        ) {
            switch (m_dragMode)
            {
                case EditorViewportNavigationMode.Planar:
                    EditorViewportNavigation.Pan(navigation, m_dragDelta, (float)Bounds.Height);
                    break;
                case EditorViewportNavigationMode.Orbit:
                    EditorViewportNavigation.Orbit(navigation, profile, m_dragDelta);
                    break;
                case EditorViewportNavigationMode.Fly:
                    var axes = new EngineVector3(
                        KeyAxis(PhysicalKey.D, PhysicalKey.A),
                        KeyAxis(PhysicalKey.E, PhysicalKey.Q),
                        KeyAxis(PhysicalKey.W, PhysicalKey.S)
                    );
                    bool fast = m_navigationKeys.Contains(PhysicalKey.ShiftLeft) || m_navigationKeys.Contains(PhysicalKey.ShiftRight);
                    EditorViewportNavigation.Fly(
                        navigation,
                        profile,
                        m_dragDelta,
                        axes,
                        fast,
                        m_capturedPointer is null ? 0f : deltaTime
                    );
                    break;
            }
        }
        m_dragDelta = default;
        if (m_wheel != 0f && m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom))
        {
            var pointer = new Vector2((float)(m_zoomPosition.X / Bounds.Width), (float)(m_zoomPosition.Y / Bounds.Height));
            EditorViewportNavigation.Zoom(navigation, profile, m_wheel, pointer, (float)width / height);
        }
        m_wheel = 0f;
        if (m_frameSelection && m_capabilities.HasFlag(EditorViewportNavigationCapabilities.FrameSelection)
            && (profile.focusBounds ?? GetSelectedBounds()) is EditorViewportFocusBounds focus
        ) {
            EditorViewportNavigation.Frame(navigation, profile, focus);
        }
        m_frameSelection = false;
    }

    private float KeyAxis(
        PhysicalKey positive,
        PhysicalKey negative
    ) => (m_navigationKeys.Contains(positive) ? 1f : 0f) - (m_navigationKeys.Contains(negative) ? 1f : 0f);

    private EditorViewportFocusBounds? GetSelectedBounds()
    {
        Transform? transform = m_interactions.selection.selectedTarget switch
        {
            GameObject gameObject when !gameObject.isDestroyed => gameObject.transform,
            Transform selected when !selected.isDestroyed => selected,
            GameComponent component when !component.isDestroyed => component.transform,
            _ => null
        };
        return transform is not null && m_interactions.TryGetModule(out SceneEdits? edits) && edits is not null
               && edits.CanEdit(transform)
               ? new EditorViewportFocusBounds(transform.worldPosition, 0.5f)
               : null;
    }

    private bool BeginNavigation(PointerPressedEventArgs args)
    {
        if (m_capturedPointer is not null)
        {
            return true;
        }
        PointerUpdateKind button = args.GetCurrentPoint(this).Properties.PointerUpdateKind;
        bool alt = (args.KeyModifiers & KeyModifiers.Alt) != 0;
        bool orbit = m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Orbit);
        bool pan = m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan);
        EditorViewportNavigationMode? mode = button switch
        {
            PointerUpdateKind.LeftButtonPressed when alt && orbit => EditorViewportNavigationMode.Orbit,
            PointerUpdateKind.LeftButtonPressed when alt && pan => EditorViewportNavigationMode.Planar,
            PointerUpdateKind.MiddleButtonPressed when pan => EditorViewportNavigationMode.Planar,
            PointerUpdateKind.RightButtonPressed when m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Fly)
                => EditorViewportNavigationMode.Fly,
            _ => null
        };
        if (mode is not EditorViewportNavigationMode drag)
        {
            return false;
        }
        m_dragMode = drag;
        m_dragButton = button;
        m_dragPosition = args.GetPosition(this);
        m_dragDelta = default;
        m_capturedPointer = args.Pointer;
        args.Pointer.Capture(this);
        return true;
    }

    private void ReleaseNavigationPointer()
    {
        IPointer? pointer = m_capturedPointer;
        m_capturedPointer = null;
        if (pointer is not null && pointer.Captured == this)
        {
            pointer.Capture(null);
        }
    }
}
