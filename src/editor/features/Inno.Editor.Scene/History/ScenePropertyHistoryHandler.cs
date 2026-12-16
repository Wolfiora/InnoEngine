using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.PROPERTY)]
internal sealed class ScenePropertyHistoryHandler : EditorHistoryHandler
{
    private const double MERGE_WINDOW_SECONDS = 1.0;
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();
    private readonly EditorSceneWorkspace m_workspace;

    internal ScenePropertyHistoryHandler(EditorSceneWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        m_workspace = workspace;
    }

    /// <summary>
    /// Validates the neutral protocol independently of the current target state.
    /// </summary>
    /// <param name="change">
    /// The borrowed history payload.
    /// </param>
    protected override void Validate(EditorHistoryChange change) => _ = ScenePropertyHistoryData.Decode(change.payload.ReadBytes());

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history availability that represents the completed operation.
    /// </returns>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        if (m_workspace.playHierarchy is not null)
        {
            return EditorHistoryAvailability.Unavailable("Local property history cannot modify a worker world.");
        }
        try
        {
            using IDisposable scope = m_workspace.EnterSceneExecutionScope();
            ScenePropertyHistoryData data = ScenePropertyHistoryData.Decode(change.payload.ReadBytes());
            EngineObject? target = m_workspace.Find<EngineObject>(data.targetID);
            if (target is null || target.isDestroyed)
            {
                return EditorHistoryAvailability.Unavailable($"Scene object '{data.targetID}' is no longer available.");
            }
            if (target is not ISerializable)
            {
                return EditorHistoryAvailability.Unavailable(
                    $"Scene object '{data.targetID}' is not serializable in the current generation."
                );
            }
            IReadOnlyList<SerializationPropertySnapshot> snapshots = m_scenePropertySerialization.CapturePropertySnapshots(
                target,
                m_workspace.serialization,
                m_workspace.assets
            );
            HashSet<string> currentProperties = snapshots
                .Select(static property => property.name)
                .ToHashSet(StringComparer.Ordinal);
            bool propertiesExist = data.deltas.All(delta => currentProperties.Contains(delta.propertyName));
            return propertiesExist
                   ? EditorHistoryAvailability.Available()
                   : EditorHistoryAvailability.Unavailable(
                       $"One or more properties affected by '{data.propertyName}' no longer exist on "
                       + $"scene object '{data.targetID}'."
                   );
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable($"Scene property history payload is invalid: {exception.Message}");
        }
    }

    /// <summary>
    /// Applies a validated change atomically at the caller-controlled commit point.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="change">
    /// The neutral change payload to query or apply.
    /// </param>
    /// <param name="direction">
    /// The history direction that determines which state is applied.
    /// </param>
    /// <returns>
    /// The validated editor history result that represents the completed operation.
    /// </returns>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        if (m_workspace.playHierarchy is not null)
        {
            return EditorHistoryResult.Failure("Local property history cannot modify a worker world.");
        }
        using IDisposable scope = m_workspace.EnterSceneExecutionScope();
        ScenePropertyHistoryData data;
        EngineObject? target;
        try
        {
            data = ScenePropertyHistoryData.Decode(change.payload.ReadBytes());
            target = m_workspace.Find<EngineObject>(data.targetID);
            if (target is null || target.isDestroyed)
            {
                return EditorHistoryResult.Failure($"Scene object '{data.targetID}' is no longer available.");
            }
        }
        catch (Exception exception)
        {
            return EditorHistoryResult.Failure(exception.Message);
        }

        byte[][] rollback;
        try
        {
            rollback = data.deltas
                .Select(delta => m_scenePropertySerialization.CaptureProperty(
                    target,
                    delta.propertyName,
                    m_workspace.serialization,
                    m_workspace.assets
                ))
                .ToArray();
        }
        catch (Exception exception)
        {
            return EditorHistoryResult.Failure(exception.Message);
        }

        bool redo = direction == EditorHistoryDirection.Redo;
        for (int index = 0; index < rollback.Length; index++)
        {
            ScenePropertyValueDelta delta = data.deltas[index];
            if (!rollback[index].AsSpan().SequenceEqual(redo ? delta.before : delta.after))
            {
                return EditorHistoryResult.Failure($"Property '{delta.propertyName}' changed since the recorded edit.");
            }
        }

        try
        {
            RestoreDeltas(target, data.deltas, redo);
            return EditorHistoryResult.Success();
        }
        catch (Exception exception)
        {
            try
            {
                for (int index = 0; index < rollback.Length; index++)
                {
                    RestoreOne(target, rollback[index]);
                }
            }
            catch (Exception rollbackException)
            {
                return StateIntegrityFailure(
                    $"Scene property restore failed: {exception.Message} Rollback failed: {rollbackException.Message}"
                );
            }
            return EditorHistoryResult.Failure(exception.Message);
        }
    }

    /// <summary>
    /// Attempts to merge without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="older">
    /// The earlier history payload considered for coalescing.
    /// </param>
    /// <param name="newer">
    /// The later history payload considered for coalescing.
    /// </param>
    /// <param name="merged">
    /// Receives the neutral coalesced payload when merging succeeds.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    protected override bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        merged = null;
        if (!string.Equals(older.mergeKey, newer.mergeKey, StringComparison.Ordinal) || older.mergeKey is null)
        {
            return false;
        }
        try
        {
            ScenePropertyHistoryData previous = ScenePropertyHistoryData.Decode(older.payload.ReadBytes());
            ScenePropertyHistoryData current = ScenePropertyHistoryData.Decode(newer.payload.ReadBytes());
            if (previous.targetID != current.targetID
                || !string.Equals(previous.propertyName, current.propertyName, StringComparison.Ordinal)
                || Stopwatch.GetElapsedTime(previous.timestamp, current.timestamp).TotalSeconds > MERGE_WINDOW_SECONDS
            ) {
                return false;
            }
            IReadOnlyDictionary<string, ScenePropertyValueDelta> previousByName = previous.deltas.ToDictionary(
                static delta => delta.propertyName,
                StringComparer.Ordinal
            );
            foreach (ScenePropertyValueDelta delta in current.deltas)
            {
                if (previousByName.TryGetValue(delta.propertyName, out ScenePropertyValueDelta? prior)
                    && !prior.after.AsSpan().SequenceEqual(delta.before)
                ) {
                    return false;
                }
            }
            IReadOnlyDictionary<string, ScenePropertyValueDelta> currentByName = current.deltas.ToDictionary(
                static delta => delta.propertyName,
                StringComparer.Ordinal
            );
            string[] names = previous.deltas
                .Select(static delta => delta.propertyName)
                .Concat(current.deltas.Select(static delta => delta.propertyName))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            ScenePropertyValueDelta[] deltas = names
                .Select(name => new ScenePropertyValueDelta(
                    name,
                    previousByName.TryGetValue(name, out ScenePropertyValueDelta? previousDelta)
                    ? previousDelta.before
                    : currentByName[name].before,
                    currentByName.TryGetValue(name, out ScenePropertyValueDelta? currentDelta)
                    ? currentDelta.after
                    : previousByName[name].after
                ))
                .Where(static delta => !delta.before.AsSpan().SequenceEqual(delta.after))
                .ToArray();
            if (deltas.Length == 0)
            {
                return false;
            }
            var data = new ScenePropertyHistoryData(
                previous.targetID,
                previous.propertyName,
                deltas,
                current.timestamp
            );
            merged = new EditorHistoryChange(
                SceneHistoryKinds.PROPERTY,
                EditorHistoryPayload.FromBytes(data.Encode()),
                older.mergeKey
            );
            return true;
        }
        catch (Exception)
        {
            // A payload that cannot be decoded is not merged. The two changes stay separate.
            return false;
        }
    }

    private void RestoreDeltas(
        EngineObject target,
        IReadOnlyList<ScenePropertyValueDelta> deltas,
        bool useAfter
    ) {
        for (int index = 0; index < deltas.Count; index++)
        {
            RestoreOne(target, useAfter ? deltas[index].after : deltas[index].before);
        }
    }

    private void RestoreOne(
        EngineObject target,
        ReadOnlySpan<byte> data
    ) {
        SerializationPropertyRestoreResult result = m_scenePropertySerialization.RestoreProperties(
            target,
            data,
            m_workspace.serialization,
            m_workspace.assets
        );
        if (!IsComplete(result))
        {
            throw new InvalidOperationException("The scene property restore was incomplete.");
        }
    }

    private static bool IsComplete(SerializationPropertyRestoreResult result)
        => result.success && result.ignoredCount == 0 && result.restoredCount > 0;
}
