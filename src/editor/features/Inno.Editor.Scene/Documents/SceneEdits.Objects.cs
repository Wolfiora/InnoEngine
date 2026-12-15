using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private readonly SceneSubtreeSerialization m_sceneSubtreeSerialization = new();

    /// <summary>
    /// Creates a root in the captured scene or a child under the captured object.
    /// </summary>
    /// <param name="destination">
    /// The scene or parent snapshot, including its captured hierarchy revision.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The result with the exact reference of the new object on success.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play requires a paused worker.
    /// </remarks>
    public ValueTask<SceneEditResult> CreateGameObjectAsync(
        SceneObjectSnapshot destination,
        CancellationToken cancellationToken = default
    ) => CreateGameObjectCoreAsync(destination, initial: null, cancellationToken);

    /// <summary>
    /// Creates an object with its initial name and local position in one edit and one History entry.
    /// </summary>
    /// <param name="destination">
    /// The exact scene or parent snapshot and its captured hierarchy revision.
    /// </param>
    /// <param name="name">
    /// The nonblank initial display name.
    /// </param>
    /// <param name="localPosition">
    /// The finite position relative to the destination parent.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The authoritative outcome with the exact new object reference on success.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play requires a paused worker.
    /// </remarks>
    public ValueTask<SceneEditResult> CreateGameObjectAsync(
        SceneObjectSnapshot destination,
        string name,
        Vector3 localPosition,
        CancellationToken cancellationToken = default
    ) => CreateGameObjectCoreAsync(destination, (name, localPosition), cancellationToken);

    /// <summary>
    /// Instantiates a prefab in the captured authoring scene or under the captured parent object.
    /// </summary>
    /// <param name="prefabID">
    /// The persistent identity of the prefab in the asset catalog.
    /// </param>
    /// <param name="destination">
    /// The authoring scene or parent snapshot returned by SceneQueries.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The result with the exact new root reference after the subtree is recorded in History.
    /// </returns>
    public ValueTask<SceneEditResult> InstantiatePrefabAsync(
        Guid prefabID,
        SceneObjectSnapshot destination,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(destination);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (CheckInstantiatePrefab(destination) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        if (prefabID == Guid.Empty
            || !m_workspace.pipeline.TryLoad(prefabID, out PrefabAsset? prefab)
            || prefab is null
            || prefab.isMissing
        ) {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "The prefab asset is unavailable."));
        }
        SceneWorld world = m_workspace.world;
        GameScene scene = ResolveLocalTarget<GameScene>(world, destination.scene);
        Transform? parent = destination.kind == SceneObjectKind.Object
                            ? ResolveLocalTarget<GameObject>(world, destination.reference).transform
                            : null;
        GameObject instance = InstantiateLocalPrefab(prefab, scene, parent);
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied)
        {
            createdObjects = Array.AsReadOnly(new[] { EditorObjectReference.Capture(instance) })
        });
    }

    internal SceneEditResult? CheckCreateGameObject(SceneObjectSnapshot destination)
    {
        if (destination.kind is not (SceneObjectKind.Scene or SceneObjectKind.Object))
        {
            return new(SceneEditStatus.Rejected, "Choose an editable scene or object as the destination.");
        }
        if (PlayOwnerFor(destination.reference) is not { } remote)
        {
            return CheckAuthoringStructure(destination);
        }
        if (remote.Find(destination.reference) is not { isEditable: true } current)
        {
            return new(SceneEditStatus.TargetUnavailable, "The Play destination has retired.");
        }
        return current.scene != destination.scene || current.hierarchyRevision != destination.hierarchyRevision
               ? HierarchyConflict()
               : CheckOwnerAdmission(destination.reference);
    }

    internal SceneEditResult? CheckInstantiatePrefab(SceneObjectSnapshot destination)
        => destination.kind is SceneObjectKind.Scene or SceneObjectKind.Object
           ? CheckAuthoringStructure(destination)
           : new SceneEditResult(SceneEditStatus.Rejected, "Choose an editable authoring scene or object as the destination.");

    private ValueTask<SceneEditResult> CreateGameObjectCoreAsync(
        SceneObjectSnapshot destination,
        (string name, Vector3 localPosition)? initial,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(destination);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        ScriptExecutionSceneObjectCreation? creation = initial is { } state
            ? new ScriptExecutionSceneObjectCreation(state.name, state.localPosition.x, state.localPosition.y, state.localPosition.z)
            : null;
        if (creation is { isValid: false })
        {
            return ValueTask.FromResult(
                new SceneEditResult(
                    SceneEditStatus.Rejected,
                    "An initial object needs a nonblank, bounded name and a finite local position."
                )
            );
        }
        if (CheckCreateGameObject(destination) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        if (PlayOwnerFor(destination.reference) is { } remote)
        {
            ScriptExecutionSceneTarget sceneAddress = ToWorkerTarget(destination.scene);
            long sequence = remote.NextEditSequence();
            var request = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(sequence),
                sequence,
                ScriptExecutionSceneEditOperation.CreateObject,
                [],
                [new ScriptExecutionSceneRevision(sceneAddress, destination.hierarchyRevision)],
                destination: sceneAddress,
                parent: destination.kind == SceneObjectKind.Object ? ToWorkerTarget(destination.reference) : null,
                creation: creation
            );
            return SubmitPlayEditAsync(remote, request, "Create GameObject", cancellationToken);
        }

        GameScene scene = ResolveLocalTarget<GameScene>(m_workspace.world, destination.scene);
        Transform? parent = destination.kind == SceneObjectKind.Object
                            ? ResolveLocalTarget<GameObject>(m_workspace.world, destination.reference).transform
                            : null;
        GameObject created = CreateLocalGameObject(scene, parent, initial);
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied)
        {
            createdObjects = Array.AsReadOnly(new[] { EditorObjectReference.Capture(created) })
        });
    }

    private SceneEditResult? CheckAuthoringStructure(SceneObjectSnapshot target)
    {
        if (m_queries.FindHierarchyTarget(target.reference) is not { } current || current.kind != target.kind)
        {
            return new(SceneEditStatus.TargetUnavailable, "The structural edit target has retired.");
        }
        if (current.scene != target.scene || current.hierarchyRevision != target.hierarchyRevision)
        {
            return HierarchyConflict();
        }
        if (!m_workspace.canPersist || !current.isEditable)
        {
            return new(SceneEditStatus.Rejected, "This structural edit requires an editable authoring scene.");
        }
        return null;
    }

    private SceneEditResult? CheckAuthoringTargets(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) {
        if (targets.Count == 0)
        {
            return new(SceneEditStatus.Rejected, "Select at least one target.");
        }
        var seen = new HashSet<EditorObjectReference>();
        foreach (SceneObjectSnapshot target in targets)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (target.kind != kind || !seen.Add(target.reference))
            {
                return new(SceneEditStatus.Rejected, "Select distinct targets of the required kind.");
            }
            if (CheckAuthoringStructure(target) is { } failure)
            {
                return failure;
            }
        }
        return null;
    }

    private GameObject CreateLocalGameObject(
        GameScene scene,
        Transform? parent,
        (string name, Vector3 localPosition)? initial
    ) {
        const string HISTORY_NAME = "Create GameObject";
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);
        Guid? selectedBefore = GetSelectionID();
        GameObject gameObject = initial is { } state
                                ? scene.CreateObject(state.name, state.localPosition, parent)
                                : scene.CreateObject(parent: parent);
        RecordWithRollback(
            () =>
            {
                byte[] subtree = m_sceneSubtreeSerialization.Capture(
                    gameObject,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                RecordSubtree(
                    HISTORY_NAME,
                    gameObject,
                    existsBefore: false,
                    existsAfter: true,
                    subtree,
                    [],
                    selectedBefore,
                    gameObject.identity.persistentID
                );
            },
            () =>
            {
                if (gameObject.isRuntimeValid && !scene.DestroyObject(gameObject))
                {
                    throw new InvalidOperationException("The unrecorded GameObject could not be removed.");
                }
            }
        );
        return gameObject;
    }

    private GameObject InstantiateLocalPrefab(
        PrefabAsset prefab,
        GameScene scene,
        Transform? parent
    ) {
        const string HISTORY_NAME = "Instantiate Prefab";
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(scene);

        Guid? selectedBefore = GetSelectionID();
        GameObject instance = prefab.Instantiate(scene, m_workspace.serialization, m_workspace.assets, parent);
        RecordWithRollback(
            () =>
            {
                byte[] subtree = m_sceneSubtreeSerialization.Capture(
                    instance,
                    m_workspace.serialization,
                    m_workspace.assets
                );
                RecordSubtree(
                    HISTORY_NAME,
                    instance,
                    existsBefore: false,
                    existsAfter: true,
                    subtree,
                    [],
                    selectedBefore,
                    instance.identity.persistentID
                );
            },
            () =>
            {
                if (instance.isRuntimeValid && !scene.DestroyObject(instance))
                {
                    throw new InvalidOperationException("The unrecorded prefab instance could not be removed.");
                }
            }
        );
        return instance;
    }

    private bool DeleteLocalGameObject(GameObject gameObject)
    {
        const string HISTORY_NAME = "Delete GameObject";
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        m_workspace.EnsureEditable(gameObject.scene);
        if (!gameObject.isRuntimeValid)
        {
            return false;
        }
        GameScene scene = gameObject.scene;
        byte[] subtree = m_sceneSubtreeSerialization.Capture(gameObject, m_workspace.serialization, m_workspace.assets);
        SceneIncomingReferenceState[] incoming = m_workspace.references.CaptureIncoming(gameObject);
        Guid? parentID = gameObject.transform.parent?.gameObject.identity.persistentID;
        int siblingIndex = gameObject.transform.siblingIndex;
        Guid rootID = gameObject.identity.persistentID;
        Guid? selectedBefore = GetSelectionID();
        try
        {
            if (!scene.DestroyObject(gameObject))
            {
                return false;
            }
            var data = new SceneSubtreeHistoryData(
                scene.identity.persistentID,
                rootID,
                parentID,
                siblingIndex,
                existsBefore: true,
                existsAfter: false,
                subtree,
                incoming,
                selectedBefore,
                selectedAfter: null
            );
            Record(HISTORY_NAME, SceneHistoryKinds.SUBTREE, data.Encode());
        }
        catch (Exception exception)
        {
            if (m_workspace.Find<GameObject>(rootID) is not null)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }
            RollbackAndRethrow(exception, () =>
            {
                Transform? parent = parentID is Guid id
                                    ? m_workspace.Find<GameObject>(id)?.transform
                                    : null;
                _ = m_sceneSubtreeSerialization.Restore(
                    scene,
                    subtree,
                    m_workspace.serialization,
                    m_workspace.assets,
                    parent,
                    siblingIndex
                );
                RequireReferenceRestore(m_workspace.references.RestoreIncoming(incoming));
            });
        }
        return true;
    }

    private static TObject ResolveLocalTarget<TObject>(
        SceneWorld world,
        EditorObjectReference reference
    ) where TObject : EngineObject
        => world.FindCommitted<TObject>(reference.runtimeIdentity) is TObject target
           && target.identity.persistentID == reference.persistentID
           ? target
           : throw new InvalidOperationException("The edit target is no longer available in the addressed world.");
}
