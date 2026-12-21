using System.Collections.Generic;
using System.Numerics;
using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Scene;
using Inno.Scene.Components;

using EngineVector2 = Inno.Core.Mathematics.Vector2;
using EngineVector3 = Inno.Core.Mathematics.Vector3;

namespace Inno.Editor.Scene;

internal sealed class ContributorNavigation(
    EditorRenderingModule rendering,
    SceneQueries queries
) : IEditorSceneMode
{
    private Session? m_session;

    /// <inheritdoc/>
    public IEditorSceneModeSession Open(EditorSceneModeContext context)
        => m_session = new Session(rendering, queries, context);

    internal bool FrameSelection() => m_session?.FrameSelection() == true;

    private sealed class Session(
        EditorRenderingModule rendering,
        SceneQueries queries,
        EditorSceneModeContext context
    ) : IEditorSceneModeSession
    {
        private static readonly EditorViewportKindID KIND = new("inno.editor.viewport.scene");
        private readonly EditorViewportNavigation m_editorViewportNavigation = new();
        private readonly HashSet<KeyCode> m_keys = [];
        private EditorViewportNavigationCapabilities m_capabilities;
        private EditorViewportNavigationMode m_dragMode;
        private MouseButton? m_dragButton;
        private EngineVector2 m_dragPosition;
        private EngineVector2 m_dragDelta;
        private EngineVector2 m_zoomPosition;
        private EngineVector2? m_pick;
        private float m_wheel;
        private bool m_frameSelection;

        /// <inheritdoc/>
        public EditorSceneViewPlan DescribeView(EditorSceneViewSample sample)
        {
            AdvanceNavigation(sample);
            EngineVector2? pick = m_pick;
            m_pick = null;
            return new EditorSceneViewPlan { outputKind = KIND.value, showContributorGizmos = true, contributorPick = pick };
        }

        /// <inheritdoc/>
        public EditorSceneInputResult HandleInput(EditorSceneInput input)
        {
            switch (input.phase)
            {
                case EditorSceneInputPhase.Down:
                    return BeginPointer(input);
                case EditorSceneInputPhase.Move when m_dragButton is not null:
                    m_dragDelta += input.position - m_dragPosition;
                    m_dragPosition = input.position;
                    return new EditorSceneInputResult(true);
                case EditorSceneInputPhase.Up when m_dragButton is not null && input.changedButton == m_dragButton:
                    m_dragButton = null;
                    return new EditorSceneInputResult(true, release: true);
                case EditorSceneInputPhase.Wheel when m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom):
                    m_zoomPosition = input.position;
                    m_wheel += input.wheel.y;
                    return new EditorSceneInputResult(true);
                case EditorSceneInputPhase.KeyDown:
                    _ = m_keys.Add(input.key);
                    if (!input.repeat && input.key == KeyCode.F && input.modifiers == KeyModifier.None)
                    {
                        return new EditorSceneInputResult(FrameSelection());
                    }
                    break;
                case EditorSceneInputPhase.KeyUp:
                    _ = m_keys.Remove(input.key);
                    break;
            }
            return default;
        }

        /// <inheritdoc/>
        public void Cancel(EditorSceneCancelReason reason)
        {
            m_keys.Clear();
            m_dragButton = null;
            m_dragDelta = default;
            m_wheel = 0f;
            m_frameSelection = false;
            m_pick = null;
        }

        /// <inheritdoc/>
        public void Dispose() {}

        internal bool FrameSelection()
        {
            m_frameSelection = m_capabilities.HasFlag(EditorViewportNavigationCapabilities.FrameSelection);
            return m_frameSelection;
        }

        private EditorSceneInputResult BeginPointer(EditorSceneInput input)
        {
            if (m_dragButton is not null)
            {
                return new EditorSceneInputResult(true);
            }
            bool alt = (input.modifiers & KeyModifier.Alt) != 0;
            bool orbit = m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Orbit);
            bool pan = m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan);
            EditorViewportNavigationMode? mode = input.changedButton switch
            {
                MouseButton.Left when alt && orbit => EditorViewportNavigationMode.Orbit,
                MouseButton.Left when alt && pan => EditorViewportNavigationMode.Planar,
                MouseButton.Middle when pan => EditorViewportNavigationMode.Planar,
                MouseButton.Right when m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Fly)
                    => EditorViewportNavigationMode.Fly,
                _ => null
            };
            if (mode is EditorViewportNavigationMode drag)
            {
                m_dragMode = drag;
                m_dragButton = input.changedButton;
                m_dragPosition = input.position;
                m_dragDelta = default;
                return new EditorSceneInputResult(true, capture: true, focus: true);
            }
            if (input.changedButton == MouseButton.Left && !alt)
            {
                m_pick = input.position;
            }
            return new EditorSceneInputResult(m_pick.HasValue, focus: true);
        }

        private void AdvanceNavigation(EditorSceneViewSample sample)
        {
            _ = rendering.TryConfigureNavigation(
                KIND,
                context.viewportID,
                sample.pixelWidth,
                sample.pixelHeight,
                out EditorViewportNavigationProfile profile
            );
            EditorViewportNavigationState navigation = rendering.GetNavigationState(context.viewportID);
            m_capabilities = navigation.isInitialized ? profile.capabilities : EditorViewportNavigationCapabilities.None;
            if (m_capabilities == EditorViewportNavigationCapabilities.None)
            {
                return;
            }
            if (!profile.Supports(navigation.mode))
            {
                navigation.mode = profile.defaultMode;
            }
            if ((m_dragButton is not null || m_dragDelta != EngineVector2.ZERO)
                && (m_dragMode == EditorViewportNavigationMode.Planar
                    ? m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan)
                    : profile.Supports(m_dragMode))
            ) {
                var delta = new Vector2(m_dragDelta.x, m_dragDelta.y);
                switch (m_dragMode)
                {
                    case EditorViewportNavigationMode.Planar:
                        m_editorViewportNavigation.Pan(navigation, delta, sample.size.y);
                        break;
                    case EditorViewportNavigationMode.Orbit:
                        m_editorViewportNavigation.Orbit(navigation, profile, delta);
                        break;
                    case EditorViewportNavigationMode.Fly:
                        var axes = new EngineVector3(
                            KeyAxis(KeyCode.D, KeyCode.A),
                            KeyAxis(KeyCode.E, KeyCode.Q),
                            KeyAxis(KeyCode.W, KeyCode.S)
                        );
                        bool fast = m_keys.Contains(KeyCode.LeftShift) || m_keys.Contains(KeyCode.RightShift);
                        m_editorViewportNavigation.Fly(
                            navigation,
                            profile,
                            delta,
                            axes,
                            fast,
                            m_dragButton is null ? 0f : sample.deltaTime
                        );
                        break;
                }
            }
            m_dragDelta = default;
            if (m_wheel != 0f && m_capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom))
            {
                var pointer = new Vector2(m_zoomPosition.x / sample.size.x, m_zoomPosition.y / sample.size.y);
                m_editorViewportNavigation.Zoom(navigation, profile, m_wheel, pointer, (float)sample.pixelWidth / sample.pixelHeight);
            }
            m_wheel = 0f;
            if (m_frameSelection && m_capabilities.HasFlag(EditorViewportNavigationCapabilities.FrameSelection)
                && (profile.focusBounds ?? GetSelectedBounds()) is EditorViewportFocusBounds focus
            ) {
                m_editorViewportNavigation.Frame(navigation, profile, focus);
            }
            m_frameSelection = false;
        }

        private float KeyAxis(
            KeyCode positive,
            KeyCode negative
        ) => (m_keys.Contains(positive) ? 1f : 0f) - (m_keys.Contains(negative) ? 1f : 0f);

        private EditorViewportFocusBounds? GetSelectedBounds()
        {
            Transform? transform = context.selection.selectedTarget switch
            {
                GameObject gameObject when !gameObject.isDestroyed => gameObject.transform,
                Transform selected when !selected.isDestroyed => selected,
                GameBehavior component when !component.isDestroyed => component.transform,
                _ => null
            };
            return transform is not null && queries.FindHierarchyTarget(EditorObjectReference.Capture(transform)) is not null
                   ? new EditorViewportFocusBounds(transform.worldPosition, 0.5f)
                   : null;
        }
    }
}
