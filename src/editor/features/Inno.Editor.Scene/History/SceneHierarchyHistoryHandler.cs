using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorHistoryHandler(SceneHistoryKinds.HIERARCHY)]
internal sealed class SceneHierarchyHistoryHandler : EditorHistoryHandler
{
    private readonly EditorSceneWorkspace m_workspace;
    private readonly Logger m_log;

    internal SceneHierarchyHistoryHandler(
        EditorSceneWorkspace workspace,
        LogRouter logs
    ) {
        ArgumentNullException.ThrowIfNull(workspace);
        m_workspace = workspace;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<SceneHierarchyHistoryHandler>();
    }

    /// <summary>
    /// Validates the neutral protocol independently of the current target state.
    /// </summary>
    /// <param name="change">
    /// The borrowed history payload.
    /// </param>
    protected override void Validate(EditorHistoryChange change) => _ = SceneHierarchyHistoryData.Decode(change.payload.ReadBytes());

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
            SceneHierarchyHistoryData data = SceneHierarchyHistoryData.Decode(change.payload.ReadBytes());
            SceneObjectPlacement[] placements = direction == EditorHistoryDirection.Undo
                                                ? data.before
                                                : data.after;
            IReadOnlyDictionary<Guid, Guid> destinationScenes = placements.ToDictionary(
                static placement => placement.objectID,
                static placement => placement.sceneID
            );
            for (int i = 0; i < placements.Length; i++)
            {
                SceneObjectPlacement placement = placements[i];
                if (ResolveScene(placement.sceneID) is null)
                {
                    return EditorHistoryAvailability.Unavailable($"Scene '{placement.sceneID}' is no longer loaded.");
                }
                if (m_workspace.Find<GameObject>(placement.objectID) is not { isRuntimeValid: true })
                {
                    return EditorHistoryAvailability.Unavailable(
                        $"GameObject '{placement.objectID}' is no longer available."
                    );
                }
                GameObject? parent = null;
                if (placement.parentID is Guid parentID)
                {
                    parent = m_workspace.Find<GameObject>(parentID);
                    if (parent is not { isRuntimeValid: true })
                    {
                        return EditorHistoryAvailability.Unavailable(
                            $"Parent GameObject '{parentID}' is no longer available."
                        );
                    }
                }
                if (parent is not null
                    && parent.scene.identity.persistentID != placement.sceneID
                    && (!destinationScenes.TryGetValue(parent.identity.persistentID, out Guid parentDestination)
                        || parentDestination != placement.sceneID)
                ) {
                    return EditorHistoryAvailability.Unavailable(
                        $"Parent GameObject '{parent.identity.persistentID}' does not belong to destination scene '{placement.sceneID}'."
                    );
                }
            }
            return EditorHistoryAvailability.Available();
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable($"Scene hierarchy history payload is invalid: {exception.Message}");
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
        try
        {
            SceneHierarchyHistoryData data = SceneHierarchyHistoryData.Decode(change.payload.ReadBytes());
            SceneObjectPlacement[] destination = direction == EditorHistoryDirection.Undo
                                                 ? data.before
                                                 : data.after;
            SceneObjectPlacement[] rollback = Capture(destination);
            try
            {
                ApplyPlacements(destination);
            }
            catch (Exception exception)
            {
                try
                {
                    ApplyPlacements(rollback);
                }
                catch (Exception rollbackException)
                {
                    return StateIntegrityFailure(
                        $"Scene hierarchy update failed: {exception.Message} "
                        + $"Placement rollback failed: {rollbackException.Message}"
                    );
                }
                return EditorHistoryResult.Failure(exception.Message);
            }
            GameObject? selected = m_workspace.Find<GameObject>(data.selectedID);
            try
            {
                _ = context.interactions.For(context.interactions.focusedArea, selected).Select();
            }
            catch (Exception exception)
            {
                m_log.Write(LogLevel.Error, "Scene hierarchy selection notification failed: {0}", [exception]);
            }
            return EditorHistoryResult.Success();
        }
        catch (Exception exception)
        {
            return EditorHistoryResult.Failure(exception.Message);
        }
    }

    private SceneObjectPlacement[] Capture(IEnumerable<SceneObjectPlacement> placements)
        => placements.Select(placement =>
        {
            GameObject gameObject = m_workspace.Find<GameObject>(placement.objectID)
                                    ?? throw new InvalidOperationException($"GameObject '{placement.objectID}' is no longer available.");
            return new SceneObjectPlacement(
                gameObject.scene.identity.persistentID,
                placement.objectID,
                gameObject.transform.parent?.gameObject.identity.persistentID,
                gameObject.transform.siblingIndex
            );
        }).ToArray();

    private void ApplyPlacements(IReadOnlyCollection<SceneObjectPlacement> placements)
    {
        foreach (SceneObjectPlacement placement in placements.OrderBy(placement =>
                     GetHierarchyDepth(ResolveObject(placement.objectID).transform))
        ) {
            GameObject gameObject = ResolveObject(placement.objectID);
            GameScene destination = ResolveScene(placement.sceneID)
                                    ?? throw new InvalidOperationException($"Scene '{placement.sceneID}' is no longer loaded.");
            if (!ReferenceEquals(gameObject.scene, destination))
            {
                m_workspace.world.MoveGameObjectToScene(gameObject, destination);
            }
        }

        var pending = new List<SceneObjectPlacement>(placements);
        while (pending.Count > 0)
        {
            bool progressed = false;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                SceneObjectPlacement placement = pending[i];
                GameObject gameObject = ResolveObject(placement.objectID);
                Transform? parent = placement.parentID is Guid parentID
                                    ? ResolveObject(parentID).transform
                                    : null;
                if (parent is not null && IsDescendantOf(parent, gameObject.transform))
                {
                    continue;
                }
                gameObject.transform.SetParent(parent);
                gameObject.transform.SetSiblingIndex(int.MaxValue);
                pending.RemoveAt(i);
                progressed = true;
            }
            if (!progressed)
            {
                throw new InvalidOperationException("Scene hierarchy history would create a parent cycle.");
            }
        }

        foreach (SceneObjectPlacement placement in placements.OrderBy(static value => value.siblingIndex))
        {
            ResolveObject(placement.objectID).transform.SetSiblingIndex(placement.siblingIndex);
        }
    }

    private GameObject ResolveObject(Guid objectID)
        => m_workspace.Find<GameObject>(objectID) is { isRuntimeValid: true } gameObject
           ? gameObject
           : throw new InvalidOperationException($"GameObject '{objectID}' is no longer available.");

    private GameScene? ResolveScene(Guid sceneID)
        => m_workspace.Find<GameScene>(sceneID) is { isLoaded: true, isDestroyed: false } scene
           ? scene
           : null;

    private static bool IsDescendantOf(
        Transform transform,
        Transform possibleAncestor
    ) {
        for (Transform? current = transform; current is not null; current = current.parent)
        {
            if (ReferenceEquals(current, possibleAncestor))
            {
                return true;
            }
        }
        return false;
    }

    private static int GetHierarchyDepth(Transform transform)
    {
        int depth = 0;
        for (Transform? current = transform.parent; current is not null; current = current.parent)
        {
            depth++;
        }
        return depth;
    }
}
