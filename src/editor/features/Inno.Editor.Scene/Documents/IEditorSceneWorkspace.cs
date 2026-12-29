using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Editor.Scene;

/// <summary>
/// Exposes the active Edit or Play scene presentation and the persistence operations available to it.
/// </summary>
public interface IEditorSceneWorkspace
{
    /// <summary>
    /// Gets the Edit scenes outside Play Mode or the isolated runtime copies while Play Mode is active.
    /// </summary>
    IReadOnlyList<GameScene> scenes { get; }

    /// <summary>
    /// Gets the active scene from the currently presented Edit or Play world.
    /// </summary>
    GameScene? activeScene { get; }

    /// <summary>
    /// Gets whether the currently presented scenes are authoring documents that may be persisted.
    /// </summary>
    bool canPersist { get; }

    /// <summary>
    /// Gets whether a loaded scene may be changed in the current Edit or isolated Play world.
    /// </summary>
    /// <param name="scene">
    /// The scene to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> for a writable Project scene or transient scene in the presented
    /// world. Changes made during Play remain in the runtime copy and are discarded on stop.
    /// </returns>
    bool CanEdit(GameScene scene);

    /// <summary>
    /// Makes one presented scene active without changing scene order.
    /// </summary>
    /// <param name="scene">
    /// The loaded scene to activate.
    /// </param>
    /// <exception cref="System.ArgumentNullException">
    /// Thrown when <paramref name="scene"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown when the scene is not loaded by this workspace.
    /// </exception>
    void SetActiveScene(GameScene scene);

    /// <summary>
    /// Gets whether an Edit scene contains unsaved serialized changes.
    /// </summary>
    /// <param name="scene">
    /// The scene to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an Edit scene differs from its saved baseline; runtime copies always
    /// return <see langword="false"/> because they cannot be persisted.
    /// </returns>
    bool IsDirty(GameScene scene);

    /// <summary>
    /// Captures immutable authored values on the workspace owner thread for a detached document preview.
    /// </summary>
    /// <param name="scene">
    /// A loaded authoring scene.
    /// </param>
    /// <param name="previous">
    /// Optional previous capture of this scene. Unchanged values reuse its immutable nodes.
    /// </param>
    /// <returns>
    /// A generation-independent snapshot. Reference equality with the prior capture permits reuse of its encoding.
    /// </returns>
    SerializationSnapshot CapturePreview(
        GameScene scene,
        SerializationSnapshot? previous
    );

    /// <summary>
    /// Opens a scene asset additively as the active editor scene.
    /// </summary>
    /// <param name="relativePath">
    /// The source-relative scene asset path.
    /// </param>
    /// <returns>
    /// The existing loaded instance or newly loaded scene.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown while Play Mode runtime copies are active or when the asset cannot be opened.
    /// </exception>
    GameScene Open(string relativePath);

    /// <summary>
    /// Saves a scene to its existing path or into a fallback directory.
    /// </summary>
    /// <param name="scene">
    /// The scene to save.
    /// </param>
    /// <param name="currentDirectory">
    /// The fallback asset directory for an unsaved scene.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown while Play Mode runtime copies are active, when the asset cannot be persisted, or when saving would overwrite its unavailable assigned source.
    /// </exception>
    string Save(
        GameScene scene,
        string currentDirectory
    );

    /// <summary>
    /// Saves a scene into the requested asset directory.
    /// </summary>
    /// <param name="scene">
    /// The scene to save.
    /// </param>
    /// <param name="currentDirectory">
    /// The target asset directory.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown while Play Mode runtime copies are active, when the asset cannot be persisted, or when saving would overwrite its unavailable assigned source.
    /// </exception>
    string SaveToDirectory(
        GameScene scene,
        string currentDirectory
    );

    /// <summary>
    /// Captures a game object subtree as a prefab in the requested directory.
    /// </summary>
    /// <param name="gameObject">
    /// The prefab root.
    /// </param>
    /// <param name="currentDirectory">
    /// The target asset directory.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown while Play Mode runtime copies are active or when the asset cannot be persisted.
    /// </exception>
    string SavePrefab(
        GameObject gameObject,
        string currentDirectory
    );

    /// <summary>
    /// Determines whether a source path names an existing writable prefab that can be replaced in place.
    /// </summary>
    /// <param name="prefabPath">
    /// The source-relative prefab path.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when persistence is available and the path is an existing writable prefab source.
    /// </returns>
    bool CanOverwritePrefab(string prefabPath);

    /// <summary>
    /// Replaces the content of an existing prefab with one object subtree while preserving the prefab's persistent identity.
    /// </summary>
    /// <param name="gameObject">
    /// The new prefab root.
    /// </param>
    /// <param name="prefabPath">
    /// The source-relative path of the existing prefab.
    /// </param>
    /// <returns>
    /// The normalized source-relative path that was written.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown while Play Mode runtime copies are active, when the path is not an existing writable prefab or when the
    /// asset cannot be persisted.
    /// </exception>
    string OverwritePrefab(
        GameObject gameObject,
        string prefabPath
    );

    /// <summary>
    /// Tries to get the current source-relative asset path of a saved scene.
    /// </summary>
    /// <param name="scene">
    /// The scene whose path is requested.
    /// </param>
    /// <param name="relativePath">
    /// The assigned source-relative path, including a temporarily unavailable source.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a source remains assigned; availability is diagnosed separately.
    /// </returns>
    bool TryGetSourcePath(
        GameScene scene,
        out string relativePath
    );
}
