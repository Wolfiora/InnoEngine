using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Inno.Editor.Scene;

/// <summary>
/// Submits typed changes to the Editor's action and history owners from a project or plugin module.
/// Await each outcome before using its targets. Never wait synchronously inside a worker callback.
/// </summary>
public sealed class SceneEditClient
{
    private readonly SceneAuthoringClient m_client;

    internal SceneEditClient(SceneAuthoringClient client)
    {
        m_client = client;
    }

    /// <summary>
    /// Creates an empty scene.
    /// </summary>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> CreateSceneAsync() => SendAsync(SceneActionIDs.CREATE_SCENE, []);

    /// <summary>
    /// Closes a scene.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> CloseSceneAsync(SceneTarget target) => SendAsync(SceneActionIDs.UNLOAD_SCENE, [target]);

    /// <summary>
    /// Selects the active scene.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetActiveSceneAsync(SceneTarget target) => SendAsync(SceneActionIDs.SET_ACTIVE_SCENE, [target]);

    /// <summary>
    /// Opens a scene asset by its live asset target.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> LoadSceneAsync(SceneTarget target) => SendAsync(SceneActionIDs.LOAD_SCENE_ASSET, [target]);

    /// <summary>
    /// Creates an instance of the addressed prefab in the active scene.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> InstantiatePrefabAsync(SceneTarget target)
        => SendAsync(SceneActionIDs.INSTANTIATE_PREFAB_ASSET, [target]);

    /// <summary>
    /// Creates a root in a scene or a child under an object.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> CreateGameObjectAsync(SceneTarget target) => SendAsync(SceneActionIDs.CREATE_GAME_OBJECT, [target]);

    /// <summary>
    /// Deletes the selected subtrees.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> DeleteGameObjectsAsync(IReadOnlyList<SceneTarget> targets)
        => SendAsync(SceneActionIDs.DELETE_GAME_OBJECT, targets.ToArray());

    /// <summary>
    /// Duplicates the selected subtrees.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> DuplicateGameObjectsAsync(IReadOnlyList<SceneTarget> targets)
        => SendAsync(SceneActionIDs.DUPLICATE_GAME_OBJECT, targets.ToArray());

    /// <summary>
    /// Copies the first component to the remaining components.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> CopyComponentValuesAsync(IReadOnlyList<SceneTarget> targets)
        => SendAsync(SceneActionIDs.COPY_COMPONENT_VALUES, targets.ToArray());

    /// <summary>
    /// Renames a scene or game object.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="name">
    /// New display name.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> RenameAsync(
        SceneTarget target,
        string name
    ) => SendAsync(SceneActionIDs.RENAME, [target], name);

    /// <summary>
    /// Changes activation on supported targets.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="enabled">
    /// Requested activation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetEnabledAsync(
        SceneTarget target,
        bool enabled
    ) => SendAsync(SceneActionIDs.SET_ENABLED, [target], enabled);

    /// <summary>
    /// Changes the game object tag.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="tag">
    /// Declared tag.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetGameObjectTagAsync(
        SceneTarget target,
        string tag
    ) => SendAsync(SceneActionIDs.SET_OBJECT_TAG, [target], tag);

    /// <summary>
    /// Changes the game object layer.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="layer">
    /// Layer index.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetGameObjectLayerAsync(
        SceneTarget target,
        int layer
    ) => SendAsync(SceneActionIDs.SET_OBJECT_LAYER, [target], layer);

    /// <summary>
    /// Applies selected transform channels.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="assignment">
    /// Channels and coordinate space.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetTransformAsync(
        SceneTarget target,
        SceneTransformAssignment assignment
    ) => SendAsync(SceneActionIDs.SET_TRANSFORM, [target], assignment);

    /// <summary>
    /// Moves game objects relative to the final destination in the target list.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <param name="move">
    /// Placement and optional revision checks.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> MoveGameObjectsAsync(
        IReadOnlyList<SceneTarget> targets,
        SceneObjectMove move
    ) => SendAsync(SceneActionIDs.MOVE_GAME_OBJECTS, targets.ToArray(), move);

    /// <summary>
    /// Adds a component to the addressed game object.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="typeID">
    /// Stable component type identity.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> AddComponentAsync(
        SceneTarget target,
        Guid typeID
    ) => SendAsync(SceneActionIDs.ADD_COMPONENT, [target], typeID);

    /// <summary>
    /// Adds a system to the addressed scene.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="typeID">
    /// Stable system type identity.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> AddSystemAsync(
        SceneTarget target,
        Guid typeID
    ) => SendAsync(SceneActionIDs.ADD_SYSTEM, [target], typeID);

    /// <summary>
    /// Removes a component.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> RemoveComponentAsync(SceneTarget target) => SendAsync(SceneActionIDs.REMOVE_COMPONENT, [target]);

    /// <summary>
    /// Removes a system.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> RemoveSystemAsync(SceneTarget target) => SendAsync(SceneActionIDs.REMOVE_SYSTEM, [target]);

    /// <summary>
    /// Resets components to their defaults.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> ResetComponentsAsync(IReadOnlyList<SceneTarget> targets)
        => SendAsync(SceneActionIDs.RESET_COMPONENT, targets.ToArray());

    /// <summary>
    /// Resets systems to their defaults.
    /// </summary>
    /// <param name="targets">
    /// Ordered live references from the current generation.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> ResetSystemsAsync(IReadOnlyList<SceneTarget> targets)
        => SendAsync(SceneActionIDs.RESET_SYSTEM, targets.ToArray());

    /// <summary>
    /// Reorders a scene.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="index">
    /// New collection index.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetSceneIndexAsync(
        SceneTarget target,
        int index
    ) => SendAsync(SceneActionIDs.SET_SCENE_INDEX, [target], index);

    /// <summary>
    /// Reorders a component.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="index">
    /// New collection index.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetComponentIndexAsync(
        SceneTarget target,
        int index
    ) => SendAsync(SceneActionIDs.SET_COMPONENT_INDEX, [target], index);

    /// <summary>
    /// Reorders a system.
    /// </summary>
    /// <param name="target">
    /// Exact destination returned by the Editor.
    /// </param>
    /// <param name="index">
    /// New collection index.
    /// </param>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SetSystemIndexAsync(
        SceneTarget target,
        int index
    ) => SendAsync(SceneActionIDs.SET_SYSTEM_INDEX, [target], index);

    /// <summary>
    /// Reverts the most recent change in the active Editor history.
    /// </summary>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> UndoAsync() => SendAsync("editor/undo", []);

    /// <summary>
    /// Reapplies the most recently undone change.
    /// </summary>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> RedoAsync() => SendAsync("editor/redo", []);

    /// <summary>
    /// Saves dirty documents through the Editor.
    /// </summary>
    /// <returns>
    /// Final outcome with affected identities.
    /// </returns>
    public Task<SceneEditReceipt> SaveAsync() => SendAsync(SceneActionIDs.SAVE, []);

    /// <summary>
    /// Proposes a checked replacement for a sampled field.
    /// </summary>
    /// <typeparam name="T">
    /// Exact declared value type.
    /// </typeparam>
    /// <param name="field">
    /// The current sample.
    /// </param>
    /// <param name="value">
    /// Replacement value.
    /// </param>
    /// <returns>
    /// The outcome after owner confirmation.
    /// </returns>
    public Task<SceneEditReceipt> SetPropertyAsync<T>(
        SceneField field,
        T value
    ) => SendAsync(SceneActionIDs.SET_PROPERTY, [field.target], m_client.Assign(field, value), field.selection);

    /// <summary>
    /// Prepares a typed assignment for an atomic edit.
    /// </summary>
    /// <typeparam name="T">
    /// Exact declared value type.
    /// </typeparam>
    /// <param name="field">
    /// A field of the destination.
    /// </param>
    /// <param name="value">
    /// Replacement value.
    /// </param>
    /// <returns>
    /// An assignment carrying the original comparison value.
    /// </returns>
    public SceneFieldChange Assign<T>(
        SceneField field,
        T value
    ) => new(field, m_client.Assign(field, value));

    /// <summary>
    /// Replaces several properties on the same owner as one history entry.
    /// </summary>
    /// <param name="assignments">
    /// Assignments prepared with Assign.
    /// </param>
    /// <returns>
    /// The atomic outcome.
    /// </returns>
    public Task<SceneEditReceipt> SetPropertiesAsync(params SceneFieldChange[] assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Length == 0) throw new ArgumentException("Provide at least one change.", nameof(assignments));
        SceneFieldChange first = assignments[0];
        foreach (SceneFieldChange change in assignments)
        {
            ArgumentNullException.ThrowIfNull(change);
            if (change.client != m_client || change.target != first.target
                || change.selection?.version != first.selection?.version || change.selection?.component != first.selection?.component
            ) {
                throw new ArgumentException("Provide changes to one owner and selection.", nameof(assignments));
            }
        }
        return SendAsync(
            SceneActionIDs.SET_PROPERTIES,
            [assignments[0].target],
            new ScenePropertyAssignments { assignments = assignments.Select(static change => change.assignment).ToArray() },
            assignments[0].selection
        );
    }

    /// <summary>
    /// Starts a reversible gesture on first update. Dispose an unfinished gesture to request rollback.
    /// </summary>
    /// <param name="field">
    /// A writable field in the current world.
    /// </param>
    /// <returns>
    /// A handle for absolute updates, commit and cancellation.
    /// </returns>
    public SceneFieldEdit BeginPropertyEdit(SceneField field)
    {
        if (!field.canWrite) throw new InvalidOperationException(field.reason);
        return new SceneFieldEdit(m_client, field);
    }

    /// <summary>
    /// Saves the scene in a project directory.
    /// </summary>
    /// <param name="scene">
    /// Scene to save.
    /// </param>
    /// <param name="directory">
    /// Project asset directory.
    /// </param>
    /// <returns>
    /// Final save outcome.
    /// </returns>
    public Task<SceneEditReceipt> SaveSceneToDirectoryAsync(
        SceneTarget scene,
        string directory
    ) => SendAsync(SceneActionIDs.SAVE_SCENE_TO_DIRECTORY, [scene], directory);

    /// <summary>
    /// Saves an object as a new prefab.
    /// </summary>
    /// <param name="target">
    /// Root object.
    /// </param>
    /// <param name="path">
    /// New prefab asset path.
    /// </param>
    /// <returns>
    /// Final save outcome.
    /// </returns>
    public Task<SceneEditReceipt> SavePrefabAsync(
        SceneTarget target,
        string path
    ) => SendAsync(SceneActionIDs.SAVE_PREFAB_ASSET, [target], path);

    /// <summary>
    /// Replaces an existing prefab with the specified object hierarchy.
    /// </summary>
    /// <param name="target">
    /// Root object.
    /// </param>
    /// <param name="path">
    /// Existing prefab asset path.
    /// </param>
    /// <returns>
    /// Final replacement outcome.
    /// </returns>
    public Task<SceneEditReceipt> OverwritePrefabAsync(
        SceneTarget target,
        string path
    ) => SendAsync(SceneActionIDs.OVERWRITE_PREFAB_ASSET, [target], path);

    private Task<SceneEditReceipt> SendAsync(
        string id,
        SceneTarget[] targets,
        object? argument = null,
        SceneSelectionMatch? selection = null
    ) {
        string? value = argument is null ? null : m_client.Encode(argument, argument.GetType());
        return m_client.RequestAsync<SceneEditReceipt>(new SceneCall(id, targets, value, selection: selection));
    }
}
