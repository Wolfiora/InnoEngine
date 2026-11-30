using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Core.Identity;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.Settings;
using Inno.References;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using EngineColor = Inno.Core.Mathematics.Color;
using EngineQuaternion = Inno.Core.Mathematics.Quaternion;
using EngineVector3 = Inno.Core.Mathematics.Vector3;
using Gui = Inno.Editor.ImGui.ImGui;
using ImGuizmoMode = Inno.Editor.ImGui.ImGuiWidget.TransformGizmoSpace;
using ImGuizmoOperation = Inno.Editor.ImGui.ImGuiWidget.TransformGizmoOperation;

namespace Inno.Editor.Panel.SceneView;

/// <summary>
/// Presents the active Plugin provider and host-owned transform manipulation for the Scene viewport.
/// </summary>
[EditorPanel("rendering.scene-view", "Scene", order: 210, menuPath: "Viewports")]
internal sealed partial class SceneViewPanel : EditorPanel
{
    private const string C_VIEWPORT_ID = "scene-view";
    private const string C_GIZMO_CLUSTER_POPUP = "##scene-gizmo-cluster";
    private const int C_MANIPULATION_TOOL_COUNT = 4;
    private const string C_TRANSFORM_EDIT = "scene-view.transform";
    private static readonly EditorViewportKindID KIND = new("inno.editor.viewport.scene");
    private static readonly Vector2 UNAVAILABLE_PADDING = new(48f, 32f);
    private readonly EditorRenderingModule m_rendering;
    private readonly EditorInteractions m_interactions;
    private readonly SceneEdits m_sceneEdits;
    private readonly IEditorGameScenePresentation m_scenePresentation;
    private readonly EditorPlayModeLoop m_playModeLoop;
    private readonly EditorSettings m_settings;
    private readonly EditorPlanarNavigation m_planarNavigation = new();
    private IDisposable? m_settingsSubscription;
    private Vector4 m_backgroundColor;
    private NavigationDrag m_navigationDrag;
    private ImGuiMouseButton m_navigationDragButton;
    private ImGuizmoOperation m_operation = ImGuizmoOperation.Translate;
    private ImGuizmoMode m_mode = ImGuizmoMode.World;
    private RuntimeIdentity? m_gestureTarget;
    private RuntimeIdentity[] m_gestureTargets = [];
    private Identity[] m_popupGizmoOwners = [];

    internal SceneViewPanel(
        EditorRenderingModule rendering,
        EditorInteractions interactions,
        SceneEdits sceneEdits,
        IEditorGameScenePresentation scenePresentation,
        EditorPlayModeLoop playModeLoop,
        EditorSettings settings
    ) {
        ArgumentNullException.ThrowIfNull(rendering);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(sceneEdits);
        ArgumentNullException.ThrowIfNull(scenePresentation);
        ArgumentNullException.ThrowIfNull(playModeLoop);
        ArgumentNullException.ThrowIfNull(settings);
        m_rendering = rendering;
        m_interactions = interactions;
        m_sceneEdits = sceneEdits;
        m_scenePresentation = scenePresentation;
        m_playModeLoop = playModeLoop;
        m_settings = settings;
    }

    /// <summary>
    /// Gets whether use window padding is enabled for this implementation.
    /// </summary>
    public override bool useWindowPadding => false;

    /// <summary>
    /// Gets whether allow scrolling is enabled for this implementation.
    /// </summary>
    public override bool allowScrolling => false;

    /// <summary>
    /// Draws this feature using the current editor presentation context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnDraw(EditorContext context)
    {
        using IDisposable presentationScope = m_playModeLoop.EnterPresentationScope();
        _ = context;
        if (m_gestureTarget is not null && !Gui.IsMouseButtonDown(ImGuiMouseButton.Left))
        {
            CommitGesture();
        }
        Vector2 available = Gui.GetContentRegionAvailable();
        if (available.X <= 0f || available.Y <= 0f)
        {
            return;
        }
        int width = Math.Max(1, (int)MathF.Floor(available.X));
        int height = Math.Max(1, (int)MathF.Floor(available.Y));
        m_rendering.SetPresentation(C_VIEWPORT_ID, new EditorViewportPresentation(ToEngineColor(m_backgroundColor)));
        m_rendering.SetContentScope(C_VIEWPORT_ID, CreateContentScope());
        Vector2 minimum = Gui.GetCursorScreenPosition();
        Vector2 maximum = minimum + new Vector2(width, height);
        ManipulationToolbarLayout toolbar = CreateManipulationToolbarLayout(minimum, maximum);
        bool hovered = Gui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows) && Gui.IsMouseHoveringRect(minimum, maximum);
        bool toolbarHovered = IsManipulationToolbarHovered(toolbar);
        _ = m_rendering.TryConfigureNavigation(KIND, C_VIEWPORT_ID, width, height, out EditorViewportNavigationProfile navigationProfile);
        bool navigationOwnsPointer = HandleNavigation(navigationProfile, hovered && !toolbarHovered, minimum, maximum);
        if (!m_rendering.TrySubmit(KIND, C_VIEWPORT_ID, width, height, out EditorViewportOutput output))
        {
            DrawUnavailable(available, m_rendering.GetCompositionError(C_VIEWPORT_ID) ?? "No rendering model contributes to Scene View.");
            _ = DrawManipulationToolbar(toolbar);
            return;
        }

        if (!output.isReady)
        {
            DrawUnavailable(available, "Preparing Scene View GPU target...");
            _ = DrawManipulationToolbar(toolbar);
            return;
        }

        m_rendering.Draw(output, new Vector2(width, height));
        minimum = Gui.GetItemMinimum();
        maximum = Gui.GetItemMaximum();
        bool viewportClicked = Gui.IsItemClicked(ImGuiMouseButton.Left);
        toolbar = CreateManipulationToolbarLayout(minimum, maximum);
        toolbarHovered = IsManipulationToolbarHovered(toolbar);
        EditorDrawList drawList = Gui.GetDrawList();
        IReadOnlyList<(Vector2 center, EditorGizmoIcon icon)> icons;
        bool toolbarOwnsPointer;
        bool gizmoOwnsPointer;
        drawList.SplitChannels(3);
        try
        {
            drawList.SetChannel(0);
            icons = DrawGizmos(minimum, maximum);
            drawList.SetChannel(2);
            toolbarOwnsPointer = DrawManipulationToolbar(toolbar);
            drawList.SetChannel(1);
            gizmoOwnsPointer = !navigationOwnsPointer && DrawTransformGizmo(minimum, maximum, hovered && !toolbarHovered);
        }
        finally
        {
            drawList.MergeChannels();
        }

        bool iconOwnsPointer = SelectGizmoIcons(
            icons,
            viewportClicked && !toolbarOwnsPointer && !gizmoOwnsPointer && !navigationOwnsPointer
        );
        if (!viewportClicked || toolbarOwnsPointer || gizmoOwnsPointer || iconOwnsPointer || navigationOwnsPointer || Gui.GetInput().alt)
        {
            return;
        }
        Vector2 mouse = Gui.GetMousePos();
        float x = (mouse.X - minimum.X) / Math.Max(1f, maximum.X - minimum.X);
        float y = (mouse.Y - minimum.Y) / Math.Max(1f, maximum.Y - minimum.Y);
        m_rendering.HandlePointer(KIND, C_VIEWPORT_ID, width, height, x, y, button: 0);
    }

    /// <summary>
    /// Acquires resources for the visible panel interval.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnOpen(EditorContext context)
    {
        _ = context;
        ApplySettings(m_settings);
        m_settingsSubscription = m_settings.ListenChanges(ApplySettings);
    }

    /// <summary>
    /// Releases the resources owned by the visible panel interval.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnClose(EditorContext context)
    {
        _ = context;
        m_settingsSubscription?.Dispose();
        m_settingsSubscription = null;
        m_planarNavigation.Cancel();
        m_navigationDrag = NavigationDrag.None;
        m_gestureTarget = null;
        m_gestureTargets = [];
        m_rendering.Release(C_VIEWPORT_ID);
    }

    /// <summary>
    /// Captures an immutable snapshot of the current observable state.
    /// </summary>
    /// <param name="state">
    /// The lifecycle or domain state applied by this operation.
    /// </param>
    protected override void Capture(EditorState state)
    {
        EditorViewportNavigationState navigation = m_rendering.GetNavigationState(C_VIEWPORT_ID);
        state.Set("navigation.initialized", navigation.isInitialized);
        if (!navigation.isInitialized)
        {
            return;
        }
        state.Set("navigation.position.x", navigation.position.x);
        state.Set("navigation.position.y", navigation.position.y);
        state.Set("navigation.position.z", navigation.position.z);
        state.Set("navigation.rotation.x", navigation.rotation.x);
        state.Set("navigation.rotation.y", navigation.rotation.y);
        state.Set("navigation.rotation.z", navigation.rotation.z);
        state.Set("navigation.rotation.w", navigation.rotation.w);
        state.Set("navigation.pivot.x", navigation.pivot.x);
        state.Set("navigation.pivot.y", navigation.pivot.y);
        state.Set("navigation.pivot.z", navigation.pivot.z);
        state.Set("navigation.projection", (int)navigation.projection);
        state.Set("navigation.mode", (int)navigation.mode);
        state.Set("navigation.orthographicSize", navigation.orthographicSize);
        state.Set("navigation.fieldOfView", navigation.fieldOfView);
        state.Set("navigation.nearClip", navigation.nearClip);
        state.Set("navigation.farClip", navigation.farClip);
        state.Set("navigation.focusDistance", navigation.focusDistance);
        state.Set("navigation.movementSpeed", navigation.movementSpeed);
    }

    /// <summary>
    /// Restores the supplied snapshot while preserving current invariants.
    /// </summary>
    /// <param name="state">
    /// The lifecycle or domain state applied by this operation.
    /// </param>
    protected override void Restore(EditorState state)
    {
        if (!state.Get("navigation.initialized", false))
        {
            return;
        }
        var position = new EngineVector3(
            state.Get("navigation.position.x", 0f),
            state.Get("navigation.position.y", 0f),
            state.Get("navigation.position.z", 0f)
        );
        var rotation = new EngineQuaternion(
            state.Get("navigation.rotation.x", 0f),
            state.Get("navigation.rotation.y", 0f),
            state.Get("navigation.rotation.z", 0f),
            state.Get("navigation.rotation.w", 1f)
        );
        var pivot = new EngineVector3(
            state.Get("navigation.pivot.x", 0f),
            state.Get("navigation.pivot.y", 0f),
            state.Get("navigation.pivot.z", 0f)
        );
        EditorViewportProjection projection = (EditorViewportProjection)state.Get(
            "navigation.projection",
            (int)EditorViewportProjection.Orthographic
        );
        try
        {
            EditorViewportNavigationState navigation = m_rendering.GetNavigationState(C_VIEWPORT_ID);
            if (projection == EditorViewportProjection.Perspective)
            {
                navigation.ConfigurePerspective(
                    position,
                    rotation,
                    state.Get("navigation.fieldOfView", 60f),
                    state.Get("navigation.nearClip", 0.01f),
                    state.Get("navigation.farClip", 1000f)
                );
            }
            else
            {
                navigation.ConfigureOrthographic(position, rotation, state.Get("navigation.orthographicSize", 5f));
            }

            navigation.pivot = pivot;
            navigation.focusDistance = state.Get("navigation.focusDistance", 10f);
            navigation.movementSpeed = state.Get("navigation.movementSpeed", 5f);
            navigation.mode = (EditorViewportNavigationMode)state.Get("navigation.mode", (int)EditorViewportNavigationMode.Planar);
        }
        catch (ArgumentException)
        {
        // Malformed workspace camera state is ignored and the active provider supplies a fresh default.
        }
    }

    private void ApplySettings(EditorSettings settings) => m_backgroundColor = SceneViewBackgroundSetting.Read(settings);

    private ContentReadScope CreateContentScope() => m_scenePresentation.Capture();

    private void DrawUnavailable(
        Vector2 size,
        string message
    ) {
        Vector2 minimum = Gui.GetCursorScreenPosition();
        Vector2 maximum = minimum + size;
        EditorDrawList drawList = Gui.GetDrawList();
        Gui.DrawFilledRectangle(minimum, maximum, Gui.ToPackedColor(m_backgroundColor), 0);
        Gui.PushStyleColor(ImGuiCol.Text, EditorPalette.textDisabled);
        try
        {
            EditorUI.current.widgets.CenteredWrappedText(message, size, UNAVAILABLE_PADDING);
        }
        finally
        {
            Gui.PopStyleColor();
        }
    }

    private static string GizmoIconGlyph(string iconID)
        => iconID switch
    {
        "camera" => ImGuiIcon.C_CAMERA,
        "light" => ImGuiIcon.C_LIGHTBULB,
        "canvas" => ImGuiIcon.C_VECTOR_SQUARE,
        _ => ImGuiIcon.C_CIRCLE_QUESTION
    };

    private static EngineColor ToEngineColor(Vector4 value) => new(value.X, value.Y, value.Z, value.W);
}
