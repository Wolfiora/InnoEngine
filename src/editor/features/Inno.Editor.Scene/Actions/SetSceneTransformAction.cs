using System;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_TRANSFORM,
    transactional = true,
    description = "Assigns position, rotation or scale on the target game object transforms."
)]
internal sealed class SetSceneTransformAction(SceneEdits edits) : EditorAction<Transform, SceneTransformAssignment>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<Transform, SceneTransformAssignment> context)
    {
        SceneTransformAssignment value = context.argument;
        if (context.targets.Count != 1 || !edits.CanEdit(context.target)
            || value.position is null && value.rotation is null && value.scale is null
            || value.position is Vector3 position && !IsFinite(position)
            || value.scale is Vector3 scale && !IsFinite(scale)
            || value.rotation is Quaternion rotation && !IsUsable(rotation)
        ) {
            return EditorActionAvailability.Unavailable("The transform target or supplied channels are invalid.");
        }
        if (value.worldSpace && context.target.parent is Transform parent)
        {
            try
            {
                _ = parent.worldToLocalMatrix;
            }
            catch (InvalidOperationException exception)
            {
                return EditorActionAvailability.Unavailable(exception.Message);
            }
        }
        return EditorActionAvailability.available;
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<Transform, SceneTransformAssignment> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        SceneTransformAssignment value = context.argument;
        Transform target = context.target;
        string property = value.position.HasValue
                          ? nameof(Transform.localPosition)
                          : value.rotation.HasValue ? nameof(Transform.localRotation) : nameof(Transform.localScale);
        string? mergeKey = context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N");
        _ = edits.ChangeProperty(target, property, () =>
        {
            if (value.worldSpace)
            {
                target.SetWorldTransform(
                    value.position ?? target.worldPosition,
                    value.rotation ?? target.worldRotation,
                    value.scale ?? target.worldScale
                );
                return;
            }
            if (value.position is Vector3 position)
            {
                target.localPosition = position;
            }
            if (value.rotation is Quaternion rotation)
            {
                target.localRotation = rotation;
            }
            if (value.scale is Vector3 scale)
            {
                target.localScale = scale;
            }
        }, "Change Transform", mergeKey);
        return EditorActionResult.Success(EditorObjectReference.Capture(target));
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

    private static bool IsUsable(Quaternion value)
    {
        float squaredLength = value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w;
        return float.IsFinite(squaredLength) && squaredLength > 0;
    }
}
