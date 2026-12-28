using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Scene;

internal sealed class SceneSubtreeStateConverter : SerializationConverter<SceneSubtreeState>
{
    private const string ROOT_IDS_KEY = "rootIds";
    private readonly SceneGraphSerialization m_sceneGraphSerialization = new();
    private readonly SceneRestoreCompensation m_sceneRestoreCompensation = new();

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
        SceneSubtreeState value
    ) {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        IReadOnlyList<GameObject> roots = value.roots;
        GameScene scene = roots[0].scene;
        SceneStructureSnapshot structure = scene.CaptureStructure();
        var included = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        foreach (GameObject root in roots)
        {
            CollectSubtree(root, included);
        }
        SceneObjectStructureSnapshot[] entries = structure.objects
            .Where(entry => included.Contains(entry.gameObject))
            .OrderBy(entry => entry.gameObject.identity.persistentID)
            .ToArray();
        EngineObject[] allObjects = GetAllObjects(scene);
        var sourceIDs = new Dictionary<EngineObject, Guid>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < allObjects.Length; i++)
        {
            sourceIDs.Add(allObjects[i], allObjects[i].identity.persistentID);
        }
        if (value.freshIdentities)
        {
            foreach (GameObject gameObject in included)
            {
                sourceIDs[gameObject] = Guid.NewGuid();
                foreach (GameBehavior component in gameObject.GetComponents())
                {
                    sourceIDs[component] = Guid.NewGuid();
                }
            }
        }
        var references = new SceneGraphReferenceMap(scene, sourceIDs, roots.Count == 1 ? roots[0] : null);

        writer.Write(ROOT_IDS_KEY, roots.Select(root => sourceIDs[root]).ToArray());
        using (references.Enter())
        {
            m_sceneGraphSerialization.WriteObjects(
                writer,
                entries,
                sourceIDs,
                included.Contains,
                preserveRootSiblingOrder: false
            );
        }
    }

    /// <summary>
    /// Reads and validates the requested value without transferring storage ownership.
    /// </summary>
    /// <param name="reader">
    /// The reader positioned at the structured value to decode.
    /// </param>
    /// <returns>
    /// The validated scene subtree state that represents the completed operation.
    /// </returns>
    public override SceneSubtreeState Read(SerializationReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        GameScene scene = reader.context.GetRequired<GameScene>();
        Guid[] rootIDs = reader.Read<Guid[]>(ROOT_IDS_KEY);
        IReadOnlyList<SerializationReader> objectReaders = reader.ReadObjectArray(SceneGraphSerialization.OBJECTS_KEY);
        SceneGraphSerialization.ValidateMissingReferenceAliases(reader);
        SceneGraphSerialization.ValidateObjects(objectReaders);
        HashSet<Guid> graphRoots = objectReaders
            .Where(static entry => entry.Read<Guid>(SceneGraphSerialization.PARENT_ID_KEY) == Guid.Empty)
            .Select(static entry => entry.Read<Guid>(SceneGraphSerialization.OBJECT_ID_KEY))
            .ToHashSet();
        if (rootIDs.Length == 0 || rootIDs.Length != graphRoots.Count
            || rootIDs.Any(rootID => !graphRoots.Remove(rootID))
        ) {
            throw new InvalidDataException("The scene subtree roots do not match the serialized graph.");
        }
        var existing = new HashSet<GameObject>(scene.GetObjects(), ReferenceEqualityComparer.Instance);
        try
        {
            var references = new SceneGraphReferenceMap(scene);
            EngineObject[] externalObjects = GetAllObjects(scene);
            IReadOnlyList<KeyValuePair<Guid, Guid>> aliases = SceneGraphSerialization.ReadMissingReferenceAliases(reader);
            HashSet<Guid> remapped = aliases.Select(static alias => alias.Key).ToHashSet();
            for (int i = 0; i < externalObjects.Length; i++)
            {
                // A copy with fresh identities aliases its source to the restored object, which Missing state then resolves.
                if (!remapped.Contains(externalObjects[i].identity.persistentID))
                {
                    references.Register(externalObjects[i].identity.persistentID, externalObjects[i]);
                }
            }
            RestoredSceneGraph restored = SceneGraphSerialization.RestoreObjects(
                scene,
                objectReaders,
                preservePersistentIDs: true,
                references,
                aliases,
                reader.context
            );
            GameObject[] roots = rootIDs.Select(rootID => restored.objects[rootID]).ToArray();
            foreach (GameObject root in roots)
            {
                m_sceneGraphSerialization.ReconcilePrefabConnections(scene, reader.context, root, includeRestoredRoot: true);
            }
            return new SceneSubtreeState(roots);
        }
        catch (Exception exception)
        {
            m_sceneRestoreCompensation.RethrowAfterRemovingCreatedObjects(
                exception,
                scene,
                existing,
                "Scene subtree deserialization"
            );
            throw;
        }
    }

    private static EngineObject[] GetAllObjects(GameScene scene)
        => scene.GetObjects()
            .SelectMany(static gameObject => gameObject.GetComponents().Cast<EngineObject>().Prepend(gameObject))
            .Concat(scene.GetSystems())
            .ToArray();

    private static void CollectSubtree(
        GameObject gameObject,
        ISet<GameObject> result
    ) {
        _ = result.Add(gameObject);
        IReadOnlyList<Transform> children = gameObject.transform.children;
        for (int i = 0; i < children.Count; i++)
        {
            CollectSubtree(children[i].gameObject, result);
        }
    }
}
