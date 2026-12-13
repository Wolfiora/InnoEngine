using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Inno.Core.Serialization;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

internal sealed class SceneReferenceIndex(EditorSceneWorkspace workspace)
{
    private readonly ScenePropertySerialization m_serialization = new();

    internal SceneIncomingReferenceState[] CaptureIncoming(GameObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var subtreeIDs = new HashSet<Guid>();
        CollectSubtreeIDs(root, subtreeIDs);
        return CaptureIncoming(root.scene, subtreeIDs);
    }

    internal SceneIncomingReferenceState[] CaptureIncoming(
        EngineObject target,
        GameScene scene
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(scene);
        var targetIDs = new HashSet<Guid> { target.identity.persistentID };
        return CaptureIncoming(scene, targetIDs);
    }

    internal SceneReferenceRestoreResult RestoreIncoming(IReadOnlyList<SceneIncomingReferenceState> references)
    {
        var rollback = new List<SceneReferenceRollbackState>(references.Count);
        for (int i = 0; i < references.Count; i++)
        {
            SceneIncomingReferenceState reference = references[i];
            EngineObject? owner = workspace.Find<EngineObject>(reference.ownerID);
            if (owner is null || owner.isDestroyed)
            {
                return Rollback(rollback, $"Incoming reference owner '{reference.ownerID}' is unavailable.");
            }
            try
            {
                rollback.Add(CaptureRollback(owner, reference.propertyName));
                SerializationPropertyRestoreResult result = m_serialization.RestoreProperties(
                    owner,
                    reference.data,
                    workspace.serialization,
                    workspace.assets,
                    SerializationPropertyRestoreMode.CollectFailures
                );
                if (!IsComplete(result))
                {
                    return Rollback(
                        rollback,
                        $"Incoming property '{reference.propertyName}' on '{reference.ownerID}' was not restored completely."
                    );
                }
            }
            catch (Exception exception)
            {
                return Rollback(
                    rollback,
                    $"Incoming property '{reference.propertyName}' on '{reference.ownerID}' failed: {exception.Message}"
                );
            }
        }
        return SceneReferenceRestoreResult.Success();
    }

    internal SceneReferenceRollbackState[] CaptureCurrent(IReadOnlyList<SceneIncomingReferenceState> references)
    {
        var result = new SceneReferenceRollbackState[references.Count];
        for (int i = 0; i < references.Count; i++)
        {
            SceneIncomingReferenceState reference = references[i];
            EngineObject owner = workspace.Find<EngineObject>(reference.ownerID)
                                 ?? throw new InvalidOperationException(
                                     $"Incoming reference owner '{reference.ownerID}' is unavailable."
                                 );
            result[i] = CaptureRollback(owner, reference.propertyName);
        }
        return result;
    }

    internal SceneReferenceRestoreResult RestoreCurrent(IReadOnlyList<SceneReferenceRollbackState> references)
        => Rollback(references, failure: null);

    private SceneReferenceRestoreResult Rollback(
        IReadOnlyList<SceneReferenceRollbackState> rollback,
        string? failure
    ) {
        List<string> rollbackFailures = [];
        for (int i = rollback.Count - 1; i >= 0; i--)
        {
            SceneReferenceRollbackState reference = rollback[i];
            try
            {
                EngineObject owner = workspace.Find<EngineObject>(reference.ownerID)
                                     ?? throw new InvalidOperationException("The rollback owner is unavailable.");
                if (reference.data is not null)
                {
                    SerializationPropertyRestoreResult result = m_serialization.RestoreProperties(
                        owner,
                        reference.data,
                        workspace.serialization,
                        workspace.assets,
                        SerializationPropertyRestoreMode.Strict
                    );
                    if (!IsComplete(result))
                    {
                        rollbackFailures.Add($"'{reference.ownerID}.{reference.propertyName}' was incomplete");
                    }
                }
                else
                {
                    ResolveProperty(owner, reference.propertyName)
                        .SetValue(reference.runtimeValue);
                }
            }
            catch (Exception exception)
            {
                rollbackFailures.Add($"'{reference.ownerID}.{reference.propertyName}': {exception.Message}");
            }
        }
        if (rollbackFailures.Count == 0)
        {
            return failure is null ? SceneReferenceRestoreResult.Success() : SceneReferenceRestoreResult.Failure(failure);
        }
        return SceneReferenceRestoreResult.StateIntegrityLost(
            $"{failure ?? "Reference compensation failed."} Reference rollback failed: {string.Join("; ", rollbackFailures)}"
        );
    }

    private SceneReferenceRollbackState CaptureRollback(
        EngineObject owner,
        string propertyName
    ) {
        try
        {
            return new SceneReferenceRollbackState(
                owner.identity.persistentID,
                propertyName,
                m_serialization.CaptureProperty(owner, propertyName, workspace.serialization, workspace.assets),
                runtimeValue: null
            );
        }
        catch (InvalidOperationException)
        {
            SerializedProperty property = ResolveProperty(owner, propertyName);
            return new SceneReferenceRollbackState(
                owner.identity.persistentID,
                propertyName,
                data: null,
                property.GetValue()
            );
        }
    }

    private SerializedProperty ResolveProperty(
        EngineObject owner,
        string propertyName
    ) {
        if (owner is not ISerializable serializable)
        {
            throw new InvalidOperationException($"Incoming reference owner '{owner.identity.persistentID}' is not serializable.");
        }
        IReadOnlyList<SerializedProperty> properties = workspace.serialization.GetProperties(serializable);
        for (int i = 0; i < properties.Count; i++)
        {
            if (string.Equals(properties[i].name, propertyName, StringComparison.Ordinal))
            {
                return properties[i];
            }
        }
        throw new InvalidOperationException(
            $"Incoming property '{propertyName}' on '{owner.identity.persistentID}' is unavailable."
        );
    }

    private SceneIncomingReferenceState[] CaptureIncoming(
        GameScene scene,
        IReadOnlySet<Guid> targetIDs
    ) {
        List<SceneIncomingReferenceState> result = [];
        foreach (EngineObject owner in EnumerateSceneObjects(scene))
        {
            if (targetIDs.Contains(owner.identity.persistentID) || owner is not ISerializable serializable)
            {
                continue;
            }
            IReadOnlyList<SerializedProperty> properties = workspace.serialization.GetProperties(serializable);
            for (int i = 0; i < properties.Count; i++)
            {
                SerializedProperty property = properties[i];
                if (!property.canRead
                    || !ContainsReference(property.GetValue(), targetIDs, new HashSet<object>(ReferenceEqualityComparer.Instance))
                ) {
                    continue;
                }
                result.Add(
                    new SceneIncomingReferenceState(
                        owner.identity.persistentID,
                        property.name,
                        m_serialization.CaptureProperty(owner, property.name, workspace.serialization, workspace.assets)
                    )
                );
            }
        }
        return result.ToArray();
    }

    private static bool IsComplete(SerializationPropertyRestoreResult result)
        => result.success && result.ignoredCount == 0 && result.restoredCount > 0;

    private static bool ContainsReference(
        object? value,
        IReadOnlySet<Guid> targetIDs,
        ISet<object> visited
    ) {
        if (value is null)
        {
            return false;
        }
        if (value is EngineObject engineObject)
        {
            return !engineObject.isDestroyed && targetIDs.Contains(engineObject.identity.persistentID);
        }
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is string or Type or Delegate or decimal or DateTime or Guid)
        {
            return false;
        }
        if (!type.IsValueType && !visited.Add(value))
        {
            return false;
        }
        if (value is IEnumerable enumerable)
        {
            foreach (object? item in enumerable)
            {
                if (ContainsReference(item, targetIDs, visited))
                {
                    return true;
                }
            }
            return false;
        }

        for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            FieldInfo[] fields = current.GetFields(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
            );
            for (int i = 0; i < fields.Length; i++)
            {
                object? fieldValue;
                try
                {
                    fieldValue = fields[i].GetValue(value);
                }
                catch (Exception)
                {
                    // A field that cannot be read is skipped.
                    continue;
                }
                if (ContainsReference(fieldValue, targetIDs, visited))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static IEnumerable<EngineObject> EnumerateSceneObjects(GameScene scene)
    {
        IReadOnlyList<GameObject> gameObjects = scene.GetObjects();
        for (int i = 0; i < gameObjects.Count; i++)
        {
            yield return gameObjects[i];
            IReadOnlyList<GameComponent> components = gameObjects[i].GetComponents();
            for (int componentIndex = 0; componentIndex < components.Count; componentIndex++)
            {
                yield return components[componentIndex];
            }
        }
        IReadOnlyList<GameSystem> systems = scene.GetSystems();
        for (int i = 0; i < systems.Count; i++)
        {
            yield return systems[i];
        }
    }

    private static void CollectSubtreeIDs(
        GameObject gameObject,
        ISet<Guid> result
    ) {
        _ = result.Add(gameObject.identity.persistentID);
        IReadOnlyList<GameComponent> components = gameObject.GetComponents();
        for (int i = 0; i < components.Count; i++)
        {
            _ = result.Add(components[i].identity.persistentID);
        }
        IReadOnlyList<Transform> children = gameObject.transform.children;
        for (int i = 0; i < children.Count; i++)
        {
            CollectSubtreeIDs(children[i].gameObject, result);
        }
    }
}

internal readonly record struct SceneReferenceRollbackState(
    Guid ownerID,
    string propertyName,
    byte[]? data,
    object? runtimeValue
);

internal readonly record struct SceneReferenceRestoreResult(
    bool succeeded,
    bool statePreserved,
    string message
) {
    internal static SceneReferenceRestoreResult Success() => new(true, true, string.Empty);

    internal static SceneReferenceRestoreResult Failure(string message) => new(false, true, message);

    internal static SceneReferenceRestoreResult StateIntegrityLost(string message) => new(false, false, message);
}
