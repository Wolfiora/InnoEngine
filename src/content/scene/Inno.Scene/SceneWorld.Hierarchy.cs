using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Scene.Components;
using Inno.Scripting.Api;

namespace Inno.Scene;

public sealed partial class SceneWorld
{
    /// <summary>
    /// Moves the selected roots through this world, preserving selection order and descendant ownership.
    /// </summary>
    /// <param name="targets">
    /// Runtime identities of the selected GameObjects in this world.
    /// </param>
    /// <param name="destination">
    /// The runtime identity of the loaded destination scene in this world.
    /// </param>
    /// <param name="parent">
    /// The runtime identity of the new parent, or null for a move to scene roots.
    /// </param>
    /// <param name="insertionIndex">
    /// The insertion index after excluding the moved roots. An index past the end appends them.
    /// </param>
    /// <returns>
    /// Detached placements of the moved roots, or an empty list when their placement did not change.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The insertion index is negative.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A scene or target is not available in this world, or the move would form a cycle.
    /// </exception>
    /// <exception cref="AggregateException">
    /// A mutation and its compensation both failed.
    /// </exception>
    [ScriptingApiIgnore]
    public IReadOnlyList<SceneObjectPlacementChange> MoveGameObjects(
        IReadOnlyList<RuntimeIdentity> targets,
        RuntimeIdentity destination,
        RuntimeIdentity? parent,
        int insertionIndex
    ) {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentOutOfRangeException.ThrowIfNegative(insertionIndex);
        GameScene scene = FindCommitted<GameScene>(destination)
                          ?? throw new InvalidOperationException("The destination scene is unavailable in this world.");
        GameObject? parentObject = parent is RuntimeIdentity parentIdentity
                                   ? FindCommitted<GameObject>(parentIdentity)
                                     ?? throw new InvalidOperationException("The destination parent is unavailable in this world.")
                                   : null;
        if (parentObject is not null && !ReferenceEquals(parentObject.scene, scene))
        {
            throw new InvalidOperationException("The destination parent belongs to another scene.");
        }
        GameObject[] unique = targets.Distinct().Select(
            identity => (
                FindCommitted<GameObject>(identity)
                ?? throw new InvalidOperationException("A selected GameObject is unavailable in this world.")
            )
        ).ToArray();
        var selected = new HashSet<GameObject>(unique, ReferenceEqualityComparer.Instance);
        if (parentObject is not null && (selected.Contains(parentObject) || HasSelectedAncestor(parentObject, selected)))
        {
            throw new InvalidOperationException("A selection cannot be moved beneath itself.");
        }
        MoveOrigin[] origins = unique.Where(target => !HasSelectedAncestor(target, selected)).Select(CaptureMoveOrigin).ToArray();
        if (origins.Length == 0)
        {
            return [];
        }
        Transform? destinationParent = parentObject?.transform;
        int siblingCount = destinationParent?.children.Count ?? scene.rootCount;
        int movingSiblings = origins.Count(
            origin => (
                ReferenceEquals(origin.scene, scene) && ReferenceEquals(origin.parent, destinationParent)
            )
        );
        int start = Math.Min(insertionIndex, siblingCount - movingSiblings);
        if (movingSiblings == origins.Length
            && origins.Select(static origin => origin.siblingIndex).SequenceEqual(Enumerable.Range(start, origins.Length))
        ) {
            return [];
        }

        using IDisposable scope = EnterScope();
        try
        {
            foreach (MoveOrigin origin in origins)
            {
                GameObject target = origin.target;
                MoveGameObjectToScene(target, scene);
                if (!ReferenceEquals(target.transform.parent, destinationParent))
                {
                    target.transform.SetParent(destinationParent);
                }
                target.transform.SetSiblingIndex(int.MaxValue);
            }
            // Place from the end so intermediate sibling shifts preserve the selection order.
            for (int index = origins.Length - 1; index >= 0; index--)
            {
                origins[index].target.transform.SetSiblingIndex(start);
            }
            return Array.AsReadOnly(
                origins.Select(static origin => new SceneObjectPlacementChange(
                    new SceneObjectPlacement(
                        origin.scene.identity.persistentID,
                        origin.target.identity.persistentID,
                        origin.parent?.gameObject.identity.persistentID,
                        origin.siblingIndex
                    ),
                    new SceneObjectPlacement(
                        origin.target.scene.identity.persistentID,
                        origin.target.identity.persistentID,
                        origin.target.transform.parent?.gameObject.identity.persistentID,
                        origin.target.transform.siblingIndex
                    )
                )).ToArray()
            );
        }
        catch (Exception failure)
        {
            try
            {
                RestoreMoveOrigins(origins);
            }
            catch (Exception compensation)
            {
                throw new AggregateException("The scene move and its compensation both failed.", failure, compensation);
            }
            throw;
        }
    }

    /// <summary>
    /// Restores a detached set of placements atomically within this world.
    /// </summary>
    /// <param name="placements">
    /// The replacement placements of distinct, disjoint hierarchy roots.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="placements"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A target, parent, or final position is invalid.
    /// </exception>
    /// <exception cref="AggregateException">
    /// The mutation and its compensation both failed.
    /// </exception>
    [ScriptingApiIgnore]
    public void SetGameObjectPlacements(IReadOnlyList<SceneObjectPlacement> placements)
    {
        EnsureSceneSetCanChange();
        ArgumentNullException.ThrowIfNull(placements);
        var roots = new HashSet<GameObject>(ReferenceEqualityComparer.Instance);
        var destinations = new List<MoveDestination>(placements.Count);
        foreach (SceneObjectPlacement placement in placements)
        {
            GameObject target = FindCommitted<GameObject>(placement.objectID)
                                ?? throw new InvalidOperationException("The placement target is not available.");
            GameScene scene = FindCommitted<GameScene>(placement.sceneID)
                              ?? throw new InvalidOperationException("The placement scene is not available.");
            GameObject? parent = placement.parentID is Guid id
                                 ? FindCommitted<GameObject>(id)
                                   ?? throw new InvalidOperationException("The placement parent is not available.")
                                 : null;
            if (!roots.Add(target) || placement.siblingIndex < 0 || parent is not null && !ReferenceEquals(parent.scene, scene))
            {
                throw new InvalidOperationException("The placement is not valid.");
            }
            destinations.Add(new MoveDestination(target, scene, parent?.transform, placement.siblingIndex));
        }
        if (destinations.Any(
            destination => (
                HasSelectedAncestor(destination.target, roots)
                || destination.parent is not null
                   && (roots.Contains(destination.parent.gameObject) || HasSelectedAncestor(destination.parent.gameObject, roots))
            )
        )
        ) {
            throw new InvalidOperationException("The placement requires disjoint roots and stable parents.");
        }
        MoveOrigin[] origins = destinations.Select(static item => CaptureMoveOrigin(item.target)).ToArray();
        foreach (var group in destinations.GroupBy(static item => (item.scene, item.parent)))
        {
            var (scene, parent) = group.Key;
            int existing = parent?.children.Count ?? scene.rootCount;
            int finalCount = existing - origins.Count(origin => origin.scene == scene && origin.parent == parent) + group.Count();
            int[] indexes = group.Select(static item => item.siblingIndex).ToArray();
            if (indexes.Any(index => index >= finalCount) || indexes.Distinct().Count() != indexes.Length)
            {
                throw new InvalidOperationException("The final sibling positions no longer exist.");
            }
        }

        using IDisposable scope = EnterScope();
        try
        {
            foreach (MoveDestination destination in destinations)
            {
                MoveGameObjectToScene(destination.target, destination.scene);
                Transform transform = destination.target.transform;
                if (!ReferenceEquals(transform.parent, destination.parent))
                {
                    transform.SetParent(destination.parent);
                }
                transform.SetSiblingIndex(int.MaxValue);
            }
            foreach (MoveDestination destination in destinations.OrderBy(static entry => entry.siblingIndex))
            {
                destination.target.transform.SetSiblingIndex(destination.siblingIndex);
            }
        }
        catch (Exception failure)
        {
            try
            {
                RestoreMoveOrigins(origins);
            }
            catch (Exception compensation)
            {
                throw new AggregateException("The placement and its compensation both failed.", failure, compensation);
            }
            throw;
        }
    }

    private void RestoreMoveOrigins(IReadOnlyList<MoveOrigin> origins)
    {
        foreach (MoveOrigin origin in origins)
        {
            MoveGameObjectToScene(origin.target, origin.scene);
        }
        foreach (MoveOrigin origin in origins)
        {
            Transform transform = origin.target.transform;
            if (!ReferenceEquals(transform.parent, origin.parent))
            {
                origin.scene.SetParent(transform, origin.parent, worldPositionStays: false);
            }
            transform.localPosition = origin.localPosition;
            transform.localRotation = origin.localRotation;
            transform.localScale = origin.localScale;
            transform.SetSiblingIndex(int.MaxValue);
        }
        foreach (MoveOrigin origin in origins.OrderBy(static value => value.siblingIndex))
        {
            origin.target.transform.SetSiblingIndex(origin.siblingIndex);
        }
    }

    private static MoveOrigin CaptureMoveOrigin(GameObject target)
        => new(
            target,
            target.scene,
            target.transform.parent,
            target.transform.siblingIndex,
            target.transform.localPosition,
            target.transform.localRotation,
            target.transform.localScale
        );

    private static bool HasSelectedAncestor(
        GameObject target,
        HashSet<GameObject> selected
    ) {
        for (Transform? parent = target.transform.parent; parent is not null; parent = parent.parent)
        {
            if (selected.Contains(parent.gameObject))
            {
                return true;
            }
        }
        return false;
    }

    private readonly record struct MoveOrigin(
        GameObject target,
        GameScene scene,
        Transform? parent,
        int siblingIndex,
        Vector3 localPosition,
        Quaternion localRotation,
        Vector3 localScale
    );

    private readonly record struct MoveDestination(
        GameObject target,
        GameScene scene,
        Transform? parent,
        int siblingIndex
    );
}
