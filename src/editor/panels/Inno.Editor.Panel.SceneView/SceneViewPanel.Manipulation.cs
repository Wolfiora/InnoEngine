using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Inno.Core.Identity;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using EngineMatrix = Inno.Core.Mathematics.Matrix;
using EngineQuaternion = Inno.Core.Mathematics.Quaternion;
using EngineVector3 = Inno.Core.Mathematics.Vector3;
using Gui = Inno.Editor.ImGui.ImGui;
using ImGuizmoMode = Inno.Editor.ImGui.ImGuiWidget.TransformGizmoSpace;
using ImGuizmoOperation = Inno.Editor.ImGui.ImGuiWidget.TransformGizmoOperation;

namespace Inno.Editor.Panel.SceneView;

internal sealed partial class SceneViewPanel
{
    private bool DrawManipulationToolbar(ManipulationToolbarLayout layout)
    {
        EditorDrawList drawList = Gui.GetDrawList();
        Vector4 background = EditorPalette.targetHeader;
        background.W = EditorPalette.C_OPACITY_MEDIUM;
        Gui.DrawFilledRectangle(
            layout.minimum,
            layout.maximum,
            Gui.ToPackedColor(background),
            EditorUI.current.widgets.style.frameRounding
        );
        float itemX = layout.minimum.X + layout.padding;
        float itemY = layout.minimum.Y + layout.padding;
        try
        {
            if (DrawManipulationTool(
                "move",
                ImGuiIcon.C_UP_DOWN_LEFT_RIGHT,
                "Move",
                new Vector2(itemX, itemY),
                layout.itemSize,
                m_operation == ImGuizmoOperation.Translate
            )) {
                m_operation = ImGuizmoOperation.Translate;
            }

            itemY += layout.itemSize.Y + layout.spacing;
            if (DrawManipulationTool(
                "rotate",
                ImGuiIcon.C_ROTATE,
                "Rotate",
                new Vector2(itemX, itemY),
                layout.itemSize,
                m_operation == ImGuizmoOperation.Rotate
            )) {
                m_operation = ImGuizmoOperation.Rotate;
            }

            itemY += layout.itemSize.Y + layout.spacing;
            if (DrawManipulationTool(
                "scale",
                ImGuiIcon.C_UP_RIGHT_AND_DOWN_LEFT_FROM_CENTER,
                "Scale",
                new Vector2(itemX, itemY),
                layout.itemSize,
                m_operation == ImGuizmoOperation.Scale
            )) {
                m_operation = ImGuizmoOperation.Scale;
            }

            itemY += layout.itemSize.Y + layout.sectionSpacing;
            float separatorY = itemY - layout.sectionSpacing * 0.5f;
            Gui.DrawLine(
                new Vector2(layout.minimum.X + layout.padding, separatorY),
                new Vector2(layout.maximum.X - layout.padding, separatorY),
                Gui.ToPackedColor(Vector4.One),
                EditorUI.current.widgets.style.borderSize
            );
            bool supportsCoordinateSpace = m_operation != ImGuizmoOperation.Scale;
            string modeIcon = supportsCoordinateSpace && m_mode == ImGuizmoMode.World ? ImGuiIcon.C_GLOBE : ImGuiIcon.C_CUBE;
            string modeTooltip = !supportsCoordinateSpace
                ? "Coordinate Space: Local (Scale is always local)"
                : m_mode == ImGuizmoMode.Local ? "Coordinate Space: Local (axes follow the selected transform)" : "Coordinate Space: World (axes follow the world)";
            if (!supportsCoordinateSpace)
            {
                Gui.BeginDisabled(true);
            }
            bool toggleCoordinateSpace;
            try
            {
                toggleCoordinateSpace = DrawManipulationTool(
                    "coordinate_space",
                    modeIcon,
                    modeTooltip,
                    new Vector2(itemX, itemY),
                    layout.itemSize,
                    selected: false
                );
            }
            finally
            {
                if (!supportsCoordinateSpace)
                {
                    Gui.EndDisabled();
                }
            }

            if (!supportsCoordinateSpace
                && Gui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)
                && EditorUI.current.widgets.BeginMenuTooltip()
            ) {
                Gui.Text(modeTooltip);
                EditorUI.current.widgets.EndMenuTooltip();
            }

            if (toggleCoordinateSpace && supportsCoordinateSpace)
            {
                m_mode = m_mode == ImGuizmoMode.Local ? ImGuizmoMode.World : ImGuizmoMode.Local;
            }
        }
        finally
        {
            Gui.SetCursorScreenPosition(layout.viewportMaximum);
            Gui.Dummy(Vector2.Zero);
        }

        return IsManipulationToolbarHovered(layout);
    }

    private bool DrawTransformGizmo(
        Vector2 minimum,
        Vector2 maximum,
        bool canInteract
    ) {
        if (!m_rendering.TryGetManipulationSpace(C_VIEWPORT_ID, out EditorViewportManipulationSpace manipulationSpace)
            || !TryGetSelectedTransform(out Transform? selected)
        ) {
            return false;
        }

        if (m_gestureTarget is not null && !EditorUI.current.widgets.IsEditing(C_TRANSFORM_EDIT))
        {
            m_gestureTarget = null;
            m_gestureTargets = [];
        }

        Transform target = m_gestureTarget is RuntimeIdentity identity
                           && m_interactions.TryResolveIdentity(identity, out IdentityObject? resolved)
                           && resolved is Transform active ? active : selected!;
        EngineMatrix world = target.localToWorldMatrix;
        ImGuizmoOperation operation = SelectManipulationOperation(manipulationSpace.plane, m_operation);
        bool planarTranslation = manipulationSpace.plane != EditorViewportManipulationPlane.Spatial
                                 && m_operation == ImGuizmoOperation.Translate;
        TransformGizmoResult result = EditorUI.current.widgets.TransformGizmo(
            world,
            new TransformGizmoOptions
            {
                minimum = minimum,
                maximum = maximum,
                view = manipulationSpace.viewMatrix,
                projection = manipulationSpace.projectionMatrix,
                orthographic = manipulationSpace.isOrthographic,
                enabled = canInteract || m_gestureTarget is not null,
                operation = operation,
                space = m_operation == ImGuizmoOperation.Scale ? ImGuizmoMode.Local : m_mode,
                maskX = planarTranslation && manipulationSpace.plane == EditorViewportManipulationPlane.YZ,
                maskY = planarTranslation && manipulationSpace.plane == EditorViewportManipulationPlane.XZ,
                maskZ = planarTranslation && manipulationSpace.plane == EditorViewportManipulationPlane.XY
            }
        );
        if (Gui.IsKeyPressed(ImGuiKey.Escape, false) && m_gestureTarget is not null)
        {
            EditorUI.current.widgets.CancelEdits();
            m_gestureTarget = null;
            m_gestureTargets = [];
            return true;
        }

        if (result.isUsing)
        {
            if (m_gestureTarget is null)
            {
                m_gestureTarget = target.identity.runtimeIdentity;
                m_gestureTargets = SelectedTransforms().Select(value => value.identity.runtimeIdentity!.Value).ToArray();
            }

            EditorUI.current.widgets.BeginEdit(m_interactions, C_TRANSFORM_EDIT, "Transform Selection");
        }

        if (result.changed && m_gestureTargets.Length != 0)
        {
            try
            {
                EngineMatrix delta = result.matrix * EngineMatrix.Invert(world);
                foreach (RuntimeIdentity current in m_gestureTargets)
                {
                    if (!m_interactions.TryResolveIdentity(current, out IdentityObject? value) || value is not Transform transform)
                    {
                        throw new InvalidOperationException("A transform gesture target is no longer available.");
                    }
                    EngineMatrix next = delta * transform.localToWorldMatrix;
                    if (!TryReadManipulatedTransform(
                        next,
                        transform,
                        m_operation,
                        out EngineVector3 position,
                        out EngineQuaternion rotation,
                        out EngineVector3 scale
                    )
                        || !IsUsable(position, rotation, scale)
                    ) {
                        throw new InvalidOperationException("The manipulated transform is not invertible or finite.");
                    }
                    var assignment = new SceneTransformAssignment
                    {
                        worldSpace = true,
                        position = position,
                        rotation = rotation,
                        scale = scale
                    };
                    EditorActionRequest request = m_interactions.CreateRequest(
                        SceneActionIDs.C_SET_TRANSFORM,
                        assignment,
                        [EditorObjectReference.Capture(transform)]
                    );
                    EditorActionResult applied = EditorUI.current.widgets.ExecuteEdit(m_interactions, request);
                    if (!applied.succeeded)
                    {
                        throw new InvalidOperationException(applied.message);
                    }
                }
            }
            catch
            {
                EditorUI.current.widgets.CancelEdits();
                m_gestureTarget = null;
                m_gestureTargets = [];
                throw;
            }
        }

        if (!result.isUsing && m_gestureTarget is not null)
        {
            CommitGesture();
        }
        return result.isUsing || result.isOver;
    }

    private Transform[] SelectedTransforms()
    {
        List<EngineObject> selected = [];
        m_interactions.selection.CopyTargets(selected);
        Transform[] transforms = selected.Select(value => value switch
        {
            GameObject gameObject => gameObject.transform,
            GameComponent component => component.transform,
            _ => null
        }).OfType<Transform>().Distinct().ToArray();
        HashSet<Transform> set = transforms.ToHashSet();
        return transforms.Where(value => !HasSelectedAncestor(value, set)).ToArray();
    }

    private bool TryGetSelectedTransform(out Transform? transform)
    {
        transform = m_interactions.selection.selectedTarget switch
        {
            GameObject gameObject when !gameObject.isDestroyed => gameObject.transform,
            Transform selectedTransform when !selectedTransform.isDestroyed => selectedTransform,
            GameComponent component when !component.isDestroyed => component.transform,
            _ => null
        };
        return transform is not null && m_sceneEdits.CanEdit(transform);
    }

    private void CommitGesture()
    {
        if (m_gestureTarget is null)
        {
            return;
        }
        if (EditorUI.current.widgets.IsEditing(C_TRANSFORM_EDIT))
        {
            EditorUI.current.widgets.CommitEdits();
        }
        m_gestureTarget = null;
        m_gestureTargets = [];
    }

    private static bool DrawManipulationTool(
        string id,
        string icon,
        string tooltip,
        Vector2 position,
        Vector2 size,
        bool selected
    ) {
        Gui.SetCursorScreenPosition(position);
        if (selected)
        {
            Gui.PushStyleColor(ImGuiCol.Text, Vector4.One);
        }
        bool pressed;
        try
        {
            pressed = EditorUI.current.widgets.ClickableText($"scene_transform_{id}", icon, size, tooltip);
        }
        finally
        {
            if (selected)
            {
                Gui.PopStyleColor();
            }
        }

        if (selected)
        {
            Vector2 minimum = Gui.GetItemMinimum();
            Vector2 maximum = Gui.GetItemMaximum();
            float thickness = EditorUI.current.widgets.style.interactionOverlayThickness;
            Gui.DrawFilledRectangle(minimum, new Vector2(minimum.X + thickness, maximum.Y), Gui.ToPackedColor(Vector4.One), 0);
        }

        return pressed;
    }

    private static ManipulationToolbarLayout CreateManipulationToolbarLayout(
        Vector2 viewportMinimum,
        Vector2 viewportMaximum
    ) {
        float zoom = EditorUI.current.widgets.style.zoom;
        float inset = 10f * zoom;
        float padding = 4f * zoom;
        float spacing = 2f * zoom;
        float sectionSpacing = 8f * zoom;
        float itemExtent = MathF.Max(Gui.GetFrameHeight(), 26f * zoom);
        var itemSize = new Vector2(itemExtent);
        float width = itemExtent + padding * 2f;
        float height = padding * 2f + itemExtent * C_MANIPULATION_TOOL_COUNT + spacing * 2f + sectionSpacing;
        Vector2 minimum = viewportMinimum + new Vector2(inset);
        Vector2 maximum = minimum + new Vector2(width, height);
        if (maximum.X > viewportMaximum.X - inset)
        {
            float offset = maximum.X - (viewportMaximum.X - inset);
            minimum.X -= offset;
            maximum.X -= offset;
        }

        if (maximum.Y > viewportMaximum.Y - inset)
        {
            float offset = maximum.Y - (viewportMaximum.Y - inset);
            minimum.Y -= offset;
            maximum.Y -= offset;
        }

        return new ManipulationToolbarLayout(minimum, maximum, viewportMaximum, itemSize, padding, spacing, sectionSpacing);
    }

    private static bool IsManipulationToolbarHovered(ManipulationToolbarLayout layout)
        => Gui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows)
           && Gui.IsMouseHoveringRect(layout.minimum, layout.maximum);

    private static bool HasSelectedAncestor(
        Transform transform,
        ISet<Transform> selected
    ) {
        for (Transform? parent = transform.parent; parent is not null; parent = parent.parent)
        {
            if (selected.Contains(parent))
            {
                return true;
            }
        }
        return false;
    }

    private static ImGuizmoOperation SelectManipulationOperation(
        EditorViewportManipulationPlane plane,
        ImGuizmoOperation operation
    ) => operation switch
    {
        ImGuizmoOperation.Rotate => ImGuizmoOperation.Rotate,
        ImGuizmoOperation.Scale => plane switch
        {
            EditorViewportManipulationPlane.XY => ImGuizmoOperation.ScaleX | ImGuizmoOperation.ScaleY,
            EditorViewportManipulationPlane.XZ => ImGuizmoOperation.ScaleX | ImGuizmoOperation.ScaleZ,
            EditorViewportManipulationPlane.YZ => ImGuizmoOperation.ScaleY | ImGuizmoOperation.ScaleZ,
            _ => operation
        },
        _ => operation
    };

    private static bool TryReadManipulatedTransform(
        EngineMatrix matrix,
        Transform target,
        ImGuizmoOperation operation,
        out EngineVector3 position,
        out EngineQuaternion rotation,
        out EngineVector3 scale
    ) {
        position = new EngineVector3(matrix.m14, matrix.m24, matrix.m34);
        rotation = target.worldRotation;
        scale = target.worldScale;
        if (operation == ImGuizmoOperation.Translate)
        {
            return true;
        }
        if (operation == ImGuizmoOperation.Scale)
        {
            EngineMatrix original = target.localToWorldMatrix;
            scale = new EngineVector3(
                scale.x * SignedColumnRatio(original.m11, original.m21, original.m31, matrix.m11, matrix.m21, matrix.m31),
                scale.y * SignedColumnRatio(original.m12, original.m22, original.m32, matrix.m12, matrix.m22, matrix.m32),
                scale.z * SignedColumnRatio(original.m13, original.m23, original.m33, matrix.m13, matrix.m23, matrix.m33)
            );
            return true;
        }

        if (MathF.Abs(scale.x) <= 0.00001f || MathF.Abs(scale.y) <= 0.00001f || MathF.Abs(scale.z) <= 0.00001f)
        {
            return false;
        }
        var normalized = new EngineMatrix(
            matrix.m11 / scale.x,
            matrix.m12 / scale.y,
            matrix.m13 / scale.z,
            0f,
            matrix.m21 / scale.x,
            matrix.m22 / scale.y,
            matrix.m23 / scale.z,
            0f,
            matrix.m31 / scale.x,
            matrix.m32 / scale.y,
            matrix.m33 / scale.z,
            0f,
            0f,
            0f,
            0f,
            1f
        );
        rotation = EngineQuaternion.FromRotationMatrix(normalized).normalized;
        return true;
    }

    private static float SignedColumnRatio(
        float originalX,
        float originalY,
        float originalZ,
        float changedX,
        float changedY,
        float changedZ
    ) {
        float squaredLength = originalX * originalX + originalY * originalY + originalZ * originalZ;
        return squaredLength <= 0.0000000001f ? 1f : (originalX * changedX + originalY * changedY + originalZ * changedZ) / squaredLength;
    }

    private static bool IsUsable(
        EngineVector3 position,
        EngineQuaternion rotation,
        EngineVector3 scale
    ) => float.IsFinite(position.x)
         && float.IsFinite(position.y)
         && float.IsFinite(position.z)
         && float.IsFinite(rotation.x)
         && float.IsFinite(rotation.y)
         && float.IsFinite(rotation.z)
         && float.IsFinite(rotation.w)
         && float.IsFinite(scale.x)
         && float.IsFinite(scale.y)
         && float.IsFinite(scale.z)
         && MathF.Abs(scale.x) > 0.00001f
         && MathF.Abs(scale.y) > 0.00001f
         && MathF.Abs(scale.z) > 0.00001f;

    private readonly record struct ManipulationToolbarLayout(
        Vector2 minimum,
        Vector2 maximum,
        Vector2 viewportMaximum,
        Vector2 itemSize,
        float padding,
        float spacing,
        float sectionSpacing
    );
}
