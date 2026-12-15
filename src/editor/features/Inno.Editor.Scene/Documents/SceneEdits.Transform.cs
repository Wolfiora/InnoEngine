using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Assigns channels to an exact Transform through the owning scene world.
    /// </summary>
    /// <param name="target">
    /// The exact Transform component snapshot returned by SceneQueries.
    /// </param>
    /// <param name="assignment">
    /// The channels to change. Null channels keep their current values.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of one reversible transform edit.
    /// </returns>
    /// <remarks>
    /// World-space assignments require an authoring scene. Play local-space assignments require current property projections.
    /// </remarks>
    public ValueTask<SceneEditResult> SetTransformAsync(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        CancellationToken cancellationToken = default
    ) => SetTransformAsync(target, assignment, Guid.Empty, cancellationToken);

    /// <summary>
    /// Commits a local translation from a paused Play handle when the projected position
    /// still matches the displayed image. The worker rechecks the position on execution.
    /// </summary>
    /// <param name="transform">
    /// The exact Transform snapshot captured at the start of the gesture.
    /// </param>
    /// <param name="expected">
    /// Local position used to draw the handle.
    /// </param>
    /// <param name="position">
    /// Final local position on release.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission.
    /// </param>
    /// <returns>
    /// The result of a single reversible transform operation.
    /// </returns>
    public ValueTask<SceneEditResult> TranslatePlayHandleAsync(
        SceneObjectSnapshot transform,
        Vector3 expected,
        Vector3 position,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(transform);
        if (!IsFinite(expected) || PlayOwnerFor(transform.reference) is not { } owner
            || owner.FindProperty(transform.reference, nameof(Transform.localPosition)) is not { json: { } json }
            || json != m_editorValueCodec.WriteJson(expected, typeof(Vector3), m_workspace.serialization)
        ) {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Conflict, "The displayed translation handle is stale."));
        }
        return SetTransformAsync(transform, new SceneTransformAssignment { position = position }, cancellationToken);
    }

    internal SceneEditResult? CheckTransform(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment
    ) => ValidateTransform(target, assignment)
         ?? (PlayOwnerFor(target.reference) is { } remote
             ? PreparePlayTransform(remote, target, assignment, out _)
             : PrepareLocalTransform(target, assignment, out _));

    internal ValueTask<SceneEditResult> SetTransformAsync(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        Guid operationID,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.TransformChange(target, assignment, operationID), cancellationToken);

    private ValueTask<SceneEditResult> ApplyTransformChangeAsync(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        Guid operationID,
        CancellationToken cancellationToken
    ) {
        if (ValidateTransform(target, assignment) is { } invalid)
        {
            return ValueTask.FromResult(invalid);
        }
        if (PlayOwnerFor(target.reference) is { } remote)
        {
            return PreparePlayTransform(remote, target, assignment, out var properties) is { } rejected
                   ? ValueTask.FromResult(rejected)
                   : SubmitPlayPropertiesAsync(
                       remote,
                       properties,
                       "Change Transform",
                       new ScriptExecutionSceneRevision(ToWorkerTarget(target.scene), target.hierarchyRevision),
                       cancellationToken
                   );
        }
        if (PrepareLocalTransform(target, assignment, out Transform? transform) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        Transform member = transform!;
        string property = assignment.position.HasValue
                          ? nameof(Transform.localPosition)
                          : assignment.rotation.HasValue ? nameof(Transform.localRotation) : nameof(Transform.localScale);
        string? mergeKey = operationID == Guid.Empty ? null : $"gesture:{operationID:N}";
        bool changed = ChangeProperty(member, property, () =>
        {
            if (assignment.worldSpace)
            {
                member.SetWorldTransform(
                    assignment.position ?? member.worldPosition,
                    assignment.rotation ?? member.worldRotation,
                    assignment.scale ?? member.worldScale
                );
                return;
            }
            if (assignment.position is Vector3 position)
            {
                member.localPosition = position;
            }
            if (assignment.rotation is Quaternion rotation)
            {
                member.localRotation = rotation;
            }
            if (assignment.scale is Vector3 scale)
            {
                member.localScale = scale;
            }
        }, "Change Transform", mergeKey);
        return ValueTask.FromResult(new SceneEditResult(changed ? SceneEditStatus.Applied : SceneEditStatus.NoChange));
    }

    private SceneEditResult? PreparePlayTransform(
        PlaySceneHierarchy remote,
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        out ImmutableArray<ScriptExecutionScenePropertyEdit> properties
    ) {
        properties = default;
        if (remote.Find(target.reference) is not { kind: SceneObjectKind.Component, isMissing: false } current)
        {
            return new(SceneEditStatus.TargetUnavailable, "The exact Play transform has retired.");
        }
        if (current.scene != target.scene || current.hierarchyRevision != target.hierarchyRevision)
        {
            return HierarchyConflict();
        }
        if (!m_workspace.types.TryResolve(new TypeRef(current.typeID), out Type? type) || type != typeof(Transform))
        {
            return new(SceneEditStatus.Rejected, "The projected component is not a Transform.");
        }
        if (assignment.worldSpace)
        {
            return new(SceneEditStatus.Rejected, "World-space transform edits require an authoring scene.");
        }
        if (CheckOwnerAdmission(target.reference) is { } failure)
        {
            return failure;
        }

        var replacements = new List<ScenePropertyAssignment>(3);
        if (!Add(nameof(Transform.localPosition), assignment.position)
            || !Add(nameof(Transform.localRotation), assignment.rotation)
            || !Add(nameof(Transform.localScale), assignment.scale)
        ) {
            return new(SceneEditStatus.Rejected, "The Play transform property projection is not ready.");
        }
        return PreparePlayProperties(remote, [target.reference], replacements, out properties);

        bool Add<T>(
            string name,
            T? value
        ) where T : struct
        {
            if (!value.HasValue)
            {
                return true;
            }
            if (remote.FindProperty(target.reference, name) is not { json: { } json } row || row.contracts.Count == 0)
            {
                return false;
            }
            replacements.Add(new ScenePropertyAssignment
            {
                property = name,
                valueContract = row.contracts[0].contract,
                expectedJson = json,
                json = m_editorValueCodec.WriteJson(value.Value, typeof(T), m_workspace.serialization)
            });
            return true;
        }
    }

    private SceneEditResult? PrepareLocalTransform(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        out Transform? transform
    ) {
        transform = null;
        if (CheckAuthoringStructure(target) is { } failure)
        {
            return failure;
        }
        transform = m_workspace.world.FindCommitted<Transform>(target.reference.runtimeIdentity);
        if (transform is null || transform.identity.persistentID != target.reference.persistentID)
        {
            return new(SceneEditStatus.Rejected, "The target is not an authoring Transform.");
        }
        if (assignment.worldSpace && transform.parent is Transform parent)
        {
            try
            {
                _ = parent.worldToLocalMatrix;
            }
            catch (InvalidOperationException exception)
            {
                return new(SceneEditStatus.Rejected, exception.Message);
            }
        }
        return null;
    }

    private static SceneEditResult? ValidateTransform(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(assignment);
        if (target.kind != SceneObjectKind.Component
            || assignment.position is null && assignment.rotation is null && assignment.scale is null
            || assignment.position is Vector3 position && !IsFinite(position)
            || assignment.scale is Vector3 scale && !IsFinite(scale)
            || assignment.rotation is Quaternion rotation && !IsUsable(rotation)
        ) {
            return new(SceneEditStatus.Rejected, "The transform target or supplied channels are invalid.");
        }
        return null;
    }

    private static bool IsUsable(Quaternion value)
    {
        float squaredLength = value.LengthSquared();
        return float.IsFinite(squaredLength) && squaredLength > 0;
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}
