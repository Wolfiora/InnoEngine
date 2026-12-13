using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    protected override void Validate(EditorHistoryChange change) => _ = Decode(change.payload.ReadBytes());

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
        try
        {
            using IDisposable scope = m_workspace.EnterSceneExecutionScope();
            ScenePropertyHistoryData data = Decode(change.payload.ReadBytes());
            EngineObject? target = m_workspace.Find<EngineObject>(data.targetID);
            if (target is null || target.isDestroyed)
            {
                return new EditorHistoryAvailability($"Scene object '{data.targetID}' is no longer available.");
            }
            if (target is not ISerializable serializable)
            {
                return new EditorHistoryAvailability(
                    $"Scene object '{data.targetID}' is not serializable in the current generation."
                );
            }
            IReadOnlyList<SerializationPropertySnapshot> snapshots = m_workspace.IsDetachedPlayTarget(target)
                ? m_workspace.ReadDetachedPlayProperties(target)
                : m_scenePropertySerialization.CapturePropertySnapshots(target, m_workspace.serialization, m_workspace.assets);
            HashSet<string> currentProperties = snapshots
                .Select(static property => property.name)
                .ToHashSet(StringComparer.Ordinal);
            bool propertiesExist = data.deltas.All(delta => currentProperties.Contains(delta.propertyName));
            return propertiesExist
                   ? new EditorHistoryAvailability()
                   : new EditorHistoryAvailability(
                       $"One or more properties affected by '{data.propertyName}' no longer exist on "
                       + $"scene object '{data.targetID}'."
                   );
        }
        catch (Exception exception)
        {
            return new EditorHistoryAvailability($"Scene property history payload is invalid: {exception.Message}");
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
        using IDisposable scope = m_workspace.EnterSceneExecutionScope();
        ScenePropertyHistoryData data;
        EngineObject? target;
        try
        {
            data = Decode(change.payload.ReadBytes());
            target = m_workspace.Find<EngineObject>(data.targetID);
            if (target is null || target.isDestroyed)
            {
                return new EditorHistoryResult($"Scene object '{data.targetID}' is no longer available.");
            }
        }
        catch (Exception exception)
        {
            return new EditorHistoryResult(exception.Message);
        }

        byte[][] rollback;
        try
        {
            if (m_workspace.IsDetachedPlayTarget(target))
            {
                SerializationPropertySnapshot[] properties = data.deltas
                    .Select(delta => m_workspace.serialization.DecodePropertySnapshots(
                        direction == EditorHistoryDirection.Redo ? delta.after : delta.before
                    ).Single(member => member.name == delta.propertyName))
                    .ToArray();
                m_workspace.InspectDetached(target, m_workspace.serialization.EncodePropertySnapshots(properties));
                return new EditorHistoryResult();
            }
            m_workspace.RefreshPlayProperties(target);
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
            return new EditorHistoryResult(exception.Message);
        }

        try
        {
            RestoreDeltas(target, data.deltas, direction == EditorHistoryDirection.Redo);
            m_workspace.PublishPlayProperties(target, data.deltas.Select(static delta => delta.propertyName));
            return new EditorHistoryResult();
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
            return new EditorHistoryResult(exception.Message);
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
            ScenePropertyHistoryData previous = Decode(older.payload.ReadBytes());
            ScenePropertyHistoryData current = Decode(newer.payload.ReadBytes());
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
                new EditorHistoryPayload(data.Encode()),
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

    private bool IsComplete(SerializationPropertyRestoreResult result)
        => result.success && result.ignoredCount == 0 && result.restoredCount > 0;

    private ScenePropertyHistoryData Decode(byte[] bytes)
    {
        using var reader = new SceneHistoryReader(bytes, "property");
        var targetID = new Guid(reader.ReadBytes(16));
        string propertyName = reader.ReadString();
        int count = reader.ReadCount(1 + 2 * sizeof(int));
        if (count == 0)
        {
            throw new InvalidDataException("Scene property history delta count is invalid.");
        }
        var deltas = new ScenePropertyValueDelta[count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            string affectedProperty = reader.ReadString();
            if (string.IsNullOrWhiteSpace(affectedProperty) || !names.Add(affectedProperty))
            {
                throw new InvalidDataException("Scene property history contains an invalid or duplicate property name.");
            }
            deltas[index] = new ScenePropertyValueDelta(
                affectedProperty,
                reader.ReadPayload($"{affectedProperty} before"),
                reader.ReadPayload($"{affectedProperty} after")
            );
        }
        long timestamp = reader.ReadInt64();
        reader.EnsureComplete();
        return new ScenePropertyHistoryData(targetID, propertyName, deltas, timestamp);
    }
}
