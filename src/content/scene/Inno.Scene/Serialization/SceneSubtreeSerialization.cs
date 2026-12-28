using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Scene;

/// <summary>
/// Captures and restores detached GameObject subtrees with their object and component identities.
/// </summary>
public sealed class SceneSubtreeSerialization
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly SceneRestoreCompensation m_sceneRestoreCompensation = new();
    private readonly SerializedIdentityRemapper m_identityRemapper = new();

    /// <summary>
    /// Captures one live GameObject and all descendants without serializing unrelated scene objects.
    /// </summary>
    /// <param name="root">
    /// The live subtree root.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The asset-reference resolver used to encode referenced asset identities.
    /// </param>
    /// <returns>
    /// Neutral bytes containing the subtree structure, components, properties, and identity references.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="root"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the root is destroyed or detached.
    /// </exception>
    public byte[] Capture(
        GameObject root,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.isRuntimeValid)
        {
            throw new InvalidOperationException("A detached or destroyed object cannot be captured.");
        }
        return CaptureSelection([root], serialization, assets);
    }

    /// <summary>
    /// Captures the selected roots as one detached graph, retaining references between their subtrees.
    /// </summary>
    /// <param name="roots">
    /// A nonempty, ordered list of distinct, nonoverlapping roots in one loaded scene.
    /// </param>
    /// <param name="serialization">
    /// The registry that owns the current scene converters.
    /// </param>
    /// <param name="assets">
    /// The resolver used to encode referenced assets.
    /// </param>
    /// <param name="freshIdentities">
    /// Assigns new persistent identities to every captured object and component.
    /// </param>
    /// <returns>
    /// Detached data containing the subtrees in root order with external same-scene references preserved.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The roots are empty, invalid, overlap, or belong to different scenes.
    /// </exception>
    public byte[] CaptureSelection(
        IReadOnlyList<GameObject> roots,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        bool freshIdentities = false
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        _ = ValidateRoots(roots);
        SerializationContext context = m_assetSerializationContext.Create(assets);
        byte[] data = serialization.Serialize(new SceneSubtreeState(roots), context);
        // Rewriting the payload also reaches the opaque state of Missing elements, which no scene-wide alias can separate.
        return freshIdentities ? m_identityRemapper.Rewrite(data, AllocateIdentities(roots)) : data;
    }

    /// <summary>
    /// Checks that persistent state outside all selected subtrees can survive their removal.
    /// </summary>
    /// <param name="roots">
    /// A nonempty list of distinct, nonoverlapping roots in one loaded scene.
    /// </param>
    /// <param name="serialization">
    /// The registry that owns the current scene converters.
    /// </param>
    /// <param name="assets">
    /// The resolver for assets referenced by the scene.
    /// </param>
    /// <returns>
    /// False if retained references or opaque state prevent proving that the removal is reversible.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The roots are empty, invalid, overlap, or belong to different scenes.
    /// </exception>
    /// <remarks>
    /// Runs on the scene owner thread. Nonserialized references held by scripts are outside this check.
    /// </remarks>
    public bool CanRemoveSelection(
        IReadOnlyList<GameObject> roots,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);

        GameScene scene = ValidateRoots(roots);
        var removed = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<GameObject>(roots);
        while (pending.TryPop(out GameObject? current))
        {
            removed.Add(current);
            foreach (Transform child in current.transform.children)
            {
                pending.Push(child.gameObject);
            }
        }

        var survivors = new Dictionary<EngineObject, Guid>(ReferenceEqualityComparer.Instance);
        foreach (GameObject gameObject in scene.GetObjects())
        {
            bool isRemoved = removed.Contains(gameObject);
            if (gameObject.prefabInstance is { } prefab && isRemoved != removed.Contains(prefab.instanceRoot))
            {
                return false;
            }
            if (isRemoved)
            {
                continue;
            }
            survivors.Add(gameObject, gameObject.identity.persistentID);
            foreach (GameBehavior component in gameObject.GetComponents())
            {
                survivors.Add(component, component.identity.persistentID);
            }
        }
        foreach (GameSystem system in scene.GetSystems())
        {
            survivors.Add(system, system.identity.persistentID);
        }

        return SceneGraphReferenceMap.CanCaptureRetainedMembers(
            scene,
            survivors,
            serialization,
            m_assetSerializationContext.Create(assets)
        );
    }

    /// <summary>
    /// Restores a previously captured subtree into a loaded scene with its original persistent identities.
    /// </summary>
    /// <param name="scene">
    /// The loaded destination scene.
    /// </param>
    /// <param name="data">
    /// Bytes created by <see cref="Capture"/>.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The asset-reference resolver used to restore referenced asset identities.
    /// </param>
    /// <param name="parent">
    /// The optional external parent restored after the subtree is created.
    /// </param>
    /// <param name="siblingIndex">
    /// The requested sibling index under <paramref name="parent"/> or at the scene root.
    /// </param>
    /// <returns>
    /// The restored subtree root.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="scene"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the scene is unavailable or an identity conflicts.
    /// </exception>
    public GameObject Restore(
        GameScene scene,
        ReadOnlySpan<byte> data,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        Transform? parent,
        int siblingIndex
    ) => RestoreSelection(scene, data, serialization, assets, [(parent, siblingIndex)])[0];

    /// <summary>
    /// Restores a captured graph and places its roots together without changing survivor order.
    /// </summary>
    /// <param name="scene">
    /// The loaded destination scene.
    /// </param>
    /// <param name="data">
    /// The detached bytes captured from the source scene.
    /// </param>
    /// <param name="serialization">
    /// The registry that owns the current scene converters.
    /// </param>
    /// <param name="assets">
    /// The resolver used to restore referenced assets.
    /// </param>
    /// <param name="placements">
    /// The final parent and sibling index for each root, in capture order.
    /// </param>
    /// <returns>
    /// The restored roots in capture order.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A destination parent belongs to another scene.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The captured data and destinations do not describe the same number of roots.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The destination is not a live loaded scene.
    /// </exception>
    public IReadOnlyList<GameObject> RestoreSelection(
        GameScene scene,
        ReadOnlySpan<byte> data,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        IReadOnlyList<(Transform? parent, int index)> placements
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(placements);
        if (!scene.isLoaded || scene.isDestroyed)
        {
            throw new InvalidOperationException("A scene subtree can only be restored into a live loaded scene.");
        }
        foreach ((Transform? parent, _) in placements)
        {
            if (parent is not null && !ReferenceEquals(parent.gameObject.scene, scene))
            {
                throw new ArgumentException("The requested parent belongs to another scene.", nameof(placements));
            }
        }
        var existing = new HashSet<GameObject>(scene.GetObjects(), ReferenceEqualityComparer.Instance);
        try
        {
            SerializationContext context = m_assetSerializationContext.Create(assets)
                .With(scene);
            SceneSubtreeState state = serialization.Deserialize<SceneSubtreeState>(data, context);
            if (state.roots.Count != placements.Count)
            {
                throw new InvalidDataException("The captured roots do not match the requested destinations.");
            }
            for (int i = 0; i < state.roots.Count; i++)
            {
                Transform root = state.roots[i].transform;
                scene.SetParent(root, placements[i].parent, worldPositionStays: false);
                root.SetSiblingIndex(int.MaxValue);
            }
            foreach (int index in Enumerable.Range(0, placements.Count).OrderBy(i => placements[i].index))
            {
                state.roots[index].transform.SetSiblingIndex(placements[index].index);
            }
            return state.roots;
        }
        catch (Exception exception)
        {
            m_sceneRestoreCompensation.RethrowAfterRemovingCreatedObjects(
                exception,
                scene,
                existing,
                "Scene subtree restoration"
            );
            throw;
        }
    }

    /// <summary>
    /// Duplicates a live subtree beside its root with new persistent identities.
    /// </summary>
    /// <param name="root">
    /// The live subtree root to duplicate.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The asset-reference resolver used to capture and restore referenced asset identities.
    /// </param>
    /// <returns>
    /// The duplicate root, placed directly after the source under the same parent.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when an argument is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the root is destroyed or detached.
    /// </exception>
    /// <remarks>
    /// References between objects inside the subtree point at their duplicates; references to other objects in the scene are kept.
    /// </remarks>
    public GameObject Duplicate(
        GameObject root,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.isRuntimeValid)
        {
            throw new InvalidOperationException("A detached or destroyed object cannot be duplicated.");
        }
        byte[] data = CaptureSelection([root], serialization, assets, freshIdentities: true);
        return Restore(root.scene, data, serialization, assets, root.transform.parent, root.transform.siblingIndex + 1);
    }

    private static Dictionary<Guid, Guid> AllocateIdentities(IReadOnlyList<GameObject> roots)
    {
        var identities = new Dictionary<Guid, Guid>();
        List<MissingGameBehavior> missing = [];
        var pending = new Stack<GameObject>(roots);
        while (pending.TryPop(out GameObject? gameObject))
        {
            identities.Add(gameObject.identity.persistentID, Guid.NewGuid());
            foreach (GameBehavior component in gameObject.GetComponents())
            {
                identities.Add(component.identity.persistentID, Guid.NewGuid());
                if (component is MissingGameBehavior placeholder)
                {
                    missing.Add(placeholder);
                }
            }
            foreach (Transform child in gameObject.transform.children)
            {
                pending.Push(child.gameObject);
            }
        }
        foreach (MissingGameBehavior placeholder in missing)
        {
            foreach ((Guid alias, Guid persistentID) in placeholder.referenceAliases)
            {
                if (identities.TryGetValue(persistentID, out Guid identity))
                {
                    _ = identities.TryAdd(alias, identity);
                }
            }
        }
        return identities;
    }

    private static GameScene ValidateRoots(IReadOnlyList<GameObject> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (roots.Count == 0 || roots[0] is not { isRuntimeValid: true } first)
        {
            throw new ArgumentException("Select at least one live root.", nameof(roots));
        }
        GameScene scene = first.scene;
        var selected = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        foreach (GameObject root in roots)
        {
            if (root is not { isRuntimeValid: true } || root.scene != scene || !selected.Add(root))
            {
                throw new ArgumentException("Select distinct live roots in one scene.", nameof(roots));
            }
        }
        foreach (GameObject root in roots)
        {
            for (Transform? parent = root.transform.parent; parent is not null; parent = parent.parent)
            {
                if (selected.Contains(parent.gameObject))
                {
                    throw new ArgumentException("Selected roots must not overlap.", nameof(roots));
                }
            }
        }
        return scene;
    }
}
