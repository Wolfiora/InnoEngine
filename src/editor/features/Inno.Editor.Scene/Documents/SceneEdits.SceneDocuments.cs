using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Creates an additive, unsaved authoring scene and makes it active.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome and exact new scene reference on success.
    /// </returns>
    public ValueTask<SceneEditResult> CreateSceneAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (CheckCreateScene() is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        GameScene scene = CreateLocalScene();
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied)
        {
            createdObjects = Array.AsReadOnly(new[] { EditorObjectReference.Capture(scene) })
        });
    }

    /// <summary>
    /// Unloads the captured authoring scene without deleting its source asset.
    /// </summary>
    /// <param name="target">
    /// The exact scene snapshot returned by <see cref="SceneQueries"/>.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of the reversible document change.
    /// </returns>
    public ValueTask<SceneEditResult> CloseSceneAsync(
        SceneObjectSnapshot target,
        CancellationToken cancellationToken = default
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (PrepareSceneDocument(target, out GameScene? scene) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        return ValueTask.FromResult(
            CloseLocalScene(scene!)
            ? new SceneEditResult(SceneEditStatus.Applied)
            : new SceneEditResult(SceneEditStatus.TargetUnavailable, "The scene is no longer loaded.")
        );
    }

    /// <summary>
    /// Selects a loaded authoring scene as the default destination for new objects.
    /// </summary>
    /// <param name="target">
    /// The exact scene snapshot returned by <see cref="SceneQueries"/>.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The workspace outcome; changing the active scene does not edit the document.
    /// </returns>
    public ValueTask<SceneEditResult> SetActiveSceneAsync(
        SceneObjectSnapshot target,
        CancellationToken cancellationToken = default
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (PrepareSceneDocument(target, out GameScene? scene) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        if (ReferenceEquals(m_workspace.activeScene, scene))
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.NoChange));
        }
        m_workspace.SetActiveScene(scene!);
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied));
    }

    internal bool canPersistDocuments => m_workspace.canPersist;

    internal SceneEditResult? CheckCreateScene()
        => canPersistDocuments
           ? null
           : new SceneEditResult(SceneEditStatus.Rejected, "Scene documents require the authoring workspace.");

    internal SceneEditResult? CheckSceneDocument(SceneObjectSnapshot target) => PrepareSceneDocument(target, out _);

    internal EditorObjectReference OpenSceneAsset(
        AssetPath path,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        return EditorObjectReference.Capture(m_workspace.Open(path.ToString()));
    }

    internal (SceneEditResult result, int savedCount) SaveOpenScenes(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return (Canceled(), 0);
        }
        if (!canPersistDocuments)
        {
            return (new SceneEditResult(SceneEditStatus.Rejected, "Saving requires the authoring workspace."), 0);
        }
        using IDisposable operation = m_workspace.EnterSceneExecutionScope();
        GameScene[] scenes = m_workspace.scenes.ToArray();
        int savedCount = 0;
        foreach (GameScene scene in scenes)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return (Canceled(), savedCount);
            }
            try
            {
                _ = m_workspace.Save(scene, string.Empty);
                savedCount++;
            }
            catch (Exception exception)
            {
                var failure = new SceneEditResult(SceneEditStatus.Fault, $"Scene '{scene.name}' could not be saved: {exception.Message}");
                return (failure, savedCount);
            }
        }
        return (new SceneEditResult(savedCount == 0 ? SceneEditStatus.NoChange : SceneEditStatus.Applied), savedCount);
    }

    internal SceneEditResult? CheckSaveAsset(
        SceneObjectSnapshot? target,
        SceneObjectKind kind,
        string? overwritePath = null
    ) {
        if (target is null || target.kind != kind)
        {
            return new(SceneEditStatus.Rejected, "Select exactly one authoring target of the required kind.");
        }
        if (CheckAuthoringStructure(target) is { } failure)
        {
            return failure;
        }
        return overwritePath is null || m_workspace.CanOverwritePrefab(overwritePath)
               ? null
               : new SceneEditResult(SceneEditStatus.Rejected, "The destination must be an existing writable prefab asset.");
    }

    internal ValueTask<SceneEditResult> SaveSceneToDirectoryAsync(
        SceneObjectSnapshot target,
        string directory,
        CancellationToken cancellationToken
    ) => SaveAssetAsync(target, SceneObjectKind.Scene, directory, overwrite: false, cancellationToken);

    internal ValueTask<SceneEditResult> SavePrefabAssetAsync(
        SceneObjectSnapshot target,
        string path,
        bool overwrite,
        CancellationToken cancellationToken
    ) => SaveAssetAsync(target, SceneObjectKind.Object, path, overwrite, cancellationToken);

    internal SceneEditResult? CheckSetActiveScene(SceneObjectSnapshot target)
    {
        SceneEditResult? failure = PrepareSceneDocument(target, out GameScene? scene);
        return failure ?? (ReferenceEquals(m_workspace.activeScene, scene)
                           ? new SceneEditResult(SceneEditStatus.Rejected, "The scene is already active.")
                           : null);
    }

    private ValueTask<SceneEditResult> SaveAssetAsync(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        string path,
        bool overwrite,
        CancellationToken cancellationToken
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (CheckSaveAsset(target, kind, overwrite ? path : null) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        SceneWorld world = m_workspace.world;
        using IDisposable operation = m_workspace.EnterSceneExecutionScope();
        string savedPath;
        if (kind == SceneObjectKind.Scene)
        {
            savedPath = m_workspace.SaveToDirectory(ResolveLocalTarget<GameScene>(world, target.reference), path);
        }
        else
        {
            GameObject root = ResolveLocalTarget<GameObject>(world, target.reference);
            savedPath = overwrite ? m_workspace.OverwritePrefab(root, path) : m_workspace.SavePrefab(root, path);
        }
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied) { savedAssetPath = savedPath });
    }

    private SceneEditResult? PrepareSceneDocument(
        SceneObjectSnapshot target,
        out GameScene? scene
    ) {
        ArgumentNullException.ThrowIfNull(target);
        scene = null;
        if (target.kind != SceneObjectKind.Scene)
        {
            return new(SceneEditStatus.Rejected, "Select a scene document.");
        }
        if (m_queries.FindHierarchyTarget(target.reference) is not { } current)
        {
            return new(SceneEditStatus.TargetUnavailable, "The scene document has retired.");
        }
        if (current.hierarchyRevision != target.hierarchyRevision)
        {
            return HierarchyConflict();
        }
        if (CheckCreateScene() is { } failure)
        {
            return failure;
        }
        scene = m_workspace.world.FindCommitted<GameScene>(target.reference.runtimeIdentity);
        return scene is { isLoaded: true } && scene.identity.persistentID == target.reference.persistentID
               ? null
               : new SceneEditResult(SceneEditStatus.TargetUnavailable, "The scene is not loaded in the authoring workspace.");
    }
}
