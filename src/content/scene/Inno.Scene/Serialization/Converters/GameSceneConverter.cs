using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Scene;

internal sealed class GameSceneConverter : SerializationConverter<GameScene>
{
    private readonly SceneGraphSerialization m_sceneGraphSerialization = new();

    /// <summary>
    /// Writes the supplied value through the owning subsystem's validated output boundary.
    /// </summary>
    /// <param name="writer">
    /// The writer that receives the deterministic structured representation.
    /// </param>
    /// <param name="value">
    /// The concrete value read or transformed by this operation.
    /// </param>
    public override void Write(
        SerializationWriter writer,
        GameScene value
    ) {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        if (value.isDestroyed)
        {
            throw new InvalidOperationException("A destroyed scene cannot be serialized.");
        }

        SceneStructureSnapshot snapshot = value.CaptureStructure();
        IReadOnlyList<GameSystem> systems = value.GetSystems();
        var sourceIDs = new SceneGraphSourceIDs(snapshot.CaptureObjectSourceIDs(), systems);
        var references = new SceneGraphReferenceMap(value, sourceIDs);

        writer.Write(SceneGraphSerialization.SCENE_ID_KEY, value.identity.persistentID);
        writer.Write(SceneGraphSerialization.NAME_KEY, value.name);
        using (references.Enter())
        {
            m_sceneGraphSerialization.WriteObjects(
                writer,
                snapshot.objects,
                sourceIDs,
                gameObject => sourceIDs.ContainsKey(gameObject),
                preserveRootSiblingOrder: true
            );
            SceneGraphSerialization.WriteSystems(writer, systems, sourceIDs);
        }
    }

    /// <summary>
    /// Reads and validates the requested value without transferring storage ownership.
    /// </summary>
    /// <param name="reader">
    /// The reader positioned at the structured value to decode.
    /// </param>
    /// <returns>
    /// The validated game scene that represents the completed operation.
    /// </returns>
    public override GameScene Read(SerializationReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        SceneGraphSerialization.ValidateScene(reader);
        Guid sceneID = reader.Read<Guid>(SceneGraphSerialization.SCENE_ID_KEY);
        bool instantiateFromAsset = reader.context.TryGet(out AssetObject? sourceAsset) && sourceAsset is not null;
        var scene = new GameScene(
            SceneWorld.current.typeCatalog,
            reader.Read<string>(SceneGraphSerialization.NAME_KEY),
            instantiateFromAsset ? null : sceneID
        );
        if (sourceAsset is not null)
        {
            scene.SetSourceAsset(sourceAsset);
        }
        try
        {
            RestoreSceneGraph(scene, reader, preservePersistentIDs: !instantiateFromAsset);
            m_sceneGraphSerialization.ReconcilePrefabConnections(scene, reader.context);
            return scene;
        }
        catch
        {
            if (!scene.isDestroyed)
            {
                scene.Unload();
            }
            throw;
        }
    }

    /// <summary>
    /// Restores the supplied snapshot while preserving current invariants.
    /// </summary>
    /// <param name="reader">
    /// The reader positioned at the structured value to decode.
    /// </param>
    /// <param name="target">
    /// The existing target that receives the validated result.
    /// </param>
    public override void Restore(
        SerializationReader reader,
        GameScene target
    ) {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(target);
        SceneGraphSerialization.ValidateScene(reader);
        Guid sceneID = reader.Read<Guid>(SceneGraphSerialization.SCENE_ID_KEY);
        IReadOnlyDictionary<Guid, GameSystem>? retainedSystems = null;
        if (sceneID == target.identity.persistentID
            && reader.context.TryGet(out Presentation? presentation)
            && ReferenceEquals(presentation?.scene, target)
        ) {
            retainedSystems = SceneGraphSerialization.PreparePresentation(reader, target);
        }
        else
        {
            target.PrepareRestoreTarget(sceneID);
        }
        target.name = reader.Read<string>(SceneGraphSerialization.NAME_KEY);
        try
        {
            RestoreSceneGraph(target, reader, preservePersistentIDs: true, retainedSystems);
            if (retainedSystems is null)
            {
                m_sceneGraphSerialization.ReconcilePrefabConnections(target, reader.context);
            }
        }
        catch
        {
            foreach (GameSystem system in target.GetSystems().ToArray())
            {
                target.RemoveSystem(system);
            }
            GameObject[] createdObjects = target.GetObjects().ToArray();
            for (int i = 0; i < createdObjects.Length; i++)
            {
                if (createdObjects[i].isRuntimeValid)
                {
                    target.DestroyObject(createdObjects[i]);
                }
            }
            throw;
        }
    }

    /// <inheritdoc/>
    protected override bool TryCaptureKey(
        GameScene value,
        SerializationCaptureKeyBuilder key
    ) {
        if (value.isDestroyed) return false;

        // The root guard binds these local counters to one live scene. Membership and hierarchy
        // cover attachment order and parentage. A registry rebind can still change persistent IDs.
        SceneStructureSnapshot structure = value.CaptureStructure();
        key.AddValue(value.identity.persistentID);
        key.AddText(value.name);
        key.AddValue(unchecked((ulong)value.structureRevision));
        key.AddValue(value.hierarchyRevision);
        foreach (GameSystem system in value.GetSystems())
        {
            if (system is MissingGameSystem || !key.TryAddProperties(system)) return false;
            key.AddValue(system.identity.persistentID);
        }

        // Every object owns the same sealed Transform type. Establish the metadata and converter
        // guard once, then check each instance's own complete revision, including the first.
        if (structure.objects.Count > 0 && !key.TryAddProperties(structure.objects[0].gameObject.transform))
        {
            return false;
        }
        if (structure.CaptureBuiltInRevision() is not { } revision) return false;
        key.AddValue(revision);
        foreach (SceneObjectStructureSnapshot entry in structure.objects)
        {
            for (int index = 0; index < entry.components.Count; index++)
            {
                GameBehavior component = entry.components[index];
                if (component is Transform) continue;
                if (component is MissingGameBehavior || !key.TryAddProperties(component)) return false;
            }
        }
        return true;
    }

    private static void RestoreSceneGraph(
        GameScene scene,
        SerializationReader reader,
        bool preservePersistentIDs,
        IReadOnlyDictionary<Guid, GameSystem>? retainedSystems = null
    ) {
        var references = new SceneGraphReferenceMap(scene);
        RestoredSceneGraph graph = SceneGraphSerialization.RestoreObjects(
            scene,
            reader.ReadObjectArray(SceneGraphSerialization.OBJECTS_KEY),
            preservePersistentIDs,
            references,
            SceneGraphSerialization.ReadMissingReferenceAliases(reader),
            reader.context,
            restoreProperties: false,
            reconcile: retainedSystems is not null
        );
        IReadOnlyList<SerializationReader> systemReaders = reader.ReadObjectArray(SceneGraphSerialization.SYSTEMS_KEY);
        List<EngineObject> missingPlaceholders = graph.missingPlaceholders.ToList();
        IReadOnlyList<(GameSystem system, byte[] state)> systemStates = SceneGraphSerialization.CreateSystems(
            scene,
            systemReaders,
            preservePersistentIDs,
            references,
            missingPlaceholders,
            retainedSystems
        );
        SceneGraphSerialization.RestoreMissingReferenceAliases(
            graph with { missingPlaceholders = missingPlaceholders },
            references
        );
        using (references.Enter())
        {
            SerializationRegistry serialization = reader.context.GetRequired<SerializationRegistry>();
            foreach ((GameBehavior component, byte[] state) in graph.componentStates)
            {
                serialization.RestorePropertiesData(component, state, context: reader.context);
            }
            foreach ((GameSystem system, byte[] state) in systemStates)
            {
                serialization.RestorePropertiesData(system, state, context: reader.context);
            }
        }
    }

    internal sealed record Presentation(GameScene scene);
}
