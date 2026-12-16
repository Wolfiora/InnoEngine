using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

internal sealed record ScriptExecutionHierarchyDelta(
    ScriptExecutionIdentity identity,
    long baseSequence,
    long sequence,
    Guid? activeSceneID,
    ImmutableArray<Guid> sceneOrder,
    ImmutableArray<ScriptExecutionHierarchyDelta.SceneChange> scenes
) {
    internal byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, SceneEditJsonContext.Default.ScriptExecutionHierarchyDelta);

    internal static ScriptExecutionHierarchyDelta Create(
        ScriptExecutionHierarchy baseline,
        ScriptExecutionHierarchy current
    ) {
        Dictionary<Guid, ScriptExecutionHierarchyScene> previous = baseline.scenes.ToDictionary(
            static scene => scene.scene.scene.persistentID
        );
        ImmutableArray<SceneChange>.Builder changed = ImmutableArray.CreateBuilder<SceneChange>();
        foreach (ScriptExecutionHierarchyScene scene in current.scenes)
        {
            ScriptExecutionHierarchyScene? before = previous.GetValueOrDefault(scene.scene.scene.persistentID);
            if (before is null || before.scene.scene != scene.scene.scene)
            {
                changed.Add(
                    new SceneChange(scene.scene, scene.name, scene.elementRevision, ReadOrder(scene.objects), scene.objects, scene.systems)
                );
                continue;
            }

            bool ordered = before.objects.Length == scene.objects.Length;
            for (int index = 0; ordered && index < scene.objects.Length; index++)
            {
                ordered = scene.objects[index].target == before.objects[index].target;
            }
            Dictionary<ScriptExecutionSceneTarget, ScriptExecutionHierarchyObject>? previousObjects = ordered
                ? null
                : before.objects.ToDictionary(static item => item.target);
            ImmutableArray<ScriptExecutionHierarchyObject>.Builder objects = ImmutableArray.CreateBuilder<ScriptExecutionHierarchyObject>();
            for (int index = 0; index < scene.objects.Length; index++)
            {
                ScriptExecutionHierarchyObject item = scene.objects[index];
                ScriptExecutionHierarchyObject old = previousObjects is null
                                                     ? before.objects[index]
                                                     : previousObjects.GetValueOrDefault(item.target);
                if (item with { components = old.components } != old
                    || !item.components.AsSpan().SequenceEqual(old.components.AsSpan())
                ) {
                    objects.Add(item);
                }
            }
            ImmutableArray<ScriptExecutionHierarchyMember> systems = scene.systems.AsSpan().SequenceEqual(before.systems.AsSpan())
                                                                     ? default
                                                                     : scene.systems;
            if (!ordered || objects.Count != 0 || !systems.IsDefault || before.scene != scene.scene
                || before.name != scene.name || before.elementRevision != scene.elementRevision
            ) {
                changed.Add(
                    new SceneChange(
                        scene.scene,
                        scene.name,
                        scene.elementRevision,
                        ordered
                        ? default
                        : ReadOrder(scene.objects),
                        objects.ToImmutable(),
                        systems
                    )
                );
            }
        }
        return new(
            current.identity,
            baseline.sequence,
            current.sequence,
            current.activeSceneID,
            current.scenes.Select(static scene => scene.scene.scene.persistentID).ToImmutableArray(),
            changed.ToImmutable()
        );
    }

    internal static ScriptExecutionHierarchy? Apply(
        ReadOnlySpan<byte> bytes,
        ScriptExecutionIdentity identity,
        ScriptExecutionHierarchy baseline
    ) {
        ScriptExecutionHierarchyDelta? delta = JsonSerializer.Deserialize(
            bytes,
            SceneEditJsonContext.Default.ScriptExecutionHierarchyDelta
        );
        if (delta is null || delta.identity != identity || baseline.identity != identity
            || delta.baseSequence <= 0 || delta.sequence <= delta.baseSequence || delta.sequence - delta.baseSequence != 1
            || delta.sceneOrder.IsDefault || delta.sceneOrder.Length > ScriptExecutionSceneSet.SCENE_LIMIT
            || delta.scenes.IsDefault || delta.scenes.Length > delta.sceneOrder.Length
        ) {
            throw new InvalidDataException("The hierarchy change has an invalid generation, sequence or shape.");
        }
        if (delta.baseSequence != baseline.sequence)
        {
            return null;
        }

        Dictionary<Guid, ScriptExecutionHierarchyScene> previous = baseline.scenes.ToDictionary(
            static scene => scene.scene.scene.persistentID
        );
        var changes = new Dictionary<Guid, SceneChange>();
        foreach (SceneChange? change in delta.scenes)
        {
            if (change is null || !changes.TryAdd(change.scene.scene.persistentID, change))
            {
                throw new InvalidDataException("The hierarchy contains an invalid scene change.");
            }
        }

        ImmutableArray<ScriptExecutionHierarchyScene>.Builder scenes = ImmutableArray.CreateBuilder<ScriptExecutionHierarchyScene>(
            delta.sceneOrder.Length
        );
        foreach (Guid id in delta.sceneOrder)
        {
            previous.Remove(id, out ScriptExecutionHierarchyScene? before);
            if (changes.Remove(id, out SceneChange? change))
            {
                scenes.Add(change.Apply(before));
            }
            else
            {
                scenes.Add(before ?? throw new InvalidDataException("The hierarchy references a missing scene."));
            }
        }
        if (changes.Count != 0)
        {
            throw new InvalidDataException("The hierarchy contains a change for an absent scene.");
        }
        return ScriptExecutionHierarchy.Validate(
            new ScriptExecutionHierarchy(identity, delta.sequence, delta.activeSceneID, scenes.MoveToImmutable())
            {
                modules = baseline.modules
            },
            identity
        );
    }

    private static ImmutableArray<int> ReadOrder(ImmutableArray<ScriptExecutionHierarchyObject> objects)
        => objects.Select(static item => item.target.runtimeID).ToImmutableArray();

    internal sealed record SceneChange(
        ScriptExecutionSceneRevision scene,
        string name,
        ulong elementRevision,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<int> objectOrder,
        ImmutableArray<ScriptExecutionHierarchyObject> objects,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<ScriptExecutionHierarchyMember> systems
    ) {
        internal ScriptExecutionHierarchyScene Apply(ScriptExecutionHierarchyScene? before)
        {
            if (objects.IsDefault || objects.Length > ScriptExecutionHierarchy.OBJECT_LIMIT)
            {
                throw new InvalidDataException("The hierarchy has an invalid object change.");
            }
            if (before is null || before.scene.scene != scene.scene)
            {
                if (objectOrder.IsDefault || systems.IsDefault)
                {
                    throw new InvalidDataException("A new hierarchy scene is incomplete.");
                }
                before = null;
            }
            ImmutableArray<ScriptExecutionHierarchyMember> nextSystems = systems.IsDefault ? before!.systems : systems;
            if (!objectOrder.IsDefault && objectOrder.Length > ScriptExecutionHierarchy.OBJECT_LIMIT)
            {
                throw new InvalidDataException("The hierarchy object order exceeds the object limit.");
            }
            if (objectOrder.IsDefault && objects.IsEmpty)
            {
                return new(scene, name, before!.objects, nextSystems, elementRevision);
            }
            var replacements = new Dictionary<int, ScriptExecutionHierarchyObject>();
            foreach (ScriptExecutionHierarchyObject item in objects)
            {
                if (!replacements.TryAdd(item.target.runtimeID, item))
                {
                    throw new InvalidDataException("The hierarchy contains duplicate object changes.");
                }
            }
            IReadOnlyList<ScriptExecutionHierarchyObject> previous = before?.objects ?? [];
            ImmutableArray<ScriptExecutionHierarchyObject>.Builder nextObjects = ImmutableArray
                .CreateBuilder<ScriptExecutionHierarchyObject>(
                    objectOrder.IsDefault ? previous.Count : objectOrder.Length
                );
            if (objectOrder.IsDefault)
            {
                foreach (ScriptExecutionHierarchyObject item in previous)
                {
                    if (!replacements.Remove(item.target.runtimeID, out ScriptExecutionHierarchyObject replacement))
                    {
                        nextObjects.Add(item);
                        continue;
                    }
                    if (replacement.target != item.target)
                    {
                        throw new InvalidDataException("The hierarchy changed an object's identity without an order.");
                    }
                    nextObjects.Add(replacement);
                }
            }
            else
            {
                Dictionary<int, ScriptExecutionHierarchyObject> old = previous.ToDictionary(static item => item.target.runtimeID);
                foreach (int id in objectOrder)
                {
                    old.Remove(id, out ScriptExecutionHierarchyObject retained);
                    if (!replacements.Remove(id, out ScriptExecutionHierarchyObject replacement))
                    {
                        replacement = retained.target.runtimeID > 0
                                      ? retained
                                      : throw new InvalidDataException("The hierarchy order references a missing object.");
                    }
                    nextObjects.Add(replacement);
                }
            }
            if (replacements.Count != 0)
            {
                throw new InvalidDataException("The hierarchy contains a change for an absent object.");
            }
            return new(scene, name, nextObjects.MoveToImmutable(), nextSystems, elementRevision);
        }
    }
}
