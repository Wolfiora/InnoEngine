namespace Inno.Editor.Scene;

/// <summary>
/// Identifies scene authoring actions shared by presentation and automation.
/// </summary>
public static class SceneActionIDs
{
    /// <summary>
    /// Identifies changing the lifecycle enabled state of a behavior or system.
    /// </summary>
    public const string C_SET_ENABLED = "scene/set-enabled";

    /// <summary>
    /// Identifies explicit local or world transform assignment through the scene's history owner.
    /// </summary>
    public const string C_SET_TRANSFORM = "scene/set-transform";

    /// <summary>
    /// Identifies setting the explicit active state of all addressed objects.
    /// </summary>
    public const string C_SET_OBJECT_ACTIVE = "scene/set-object-active";

    /// <summary>
    /// Identifies assigning the tag of all addressed objects.
    /// </summary>
    public const string C_SET_OBJECT_TAG = "scene/set-object-tag";

    /// <summary>
    /// Identifies assigning a numeric layer slot to all addressed objects.
    /// </summary>
    public const string C_SET_OBJECT_LAYER = "scene/set-object-layer";

    /// <summary>
    /// Identifies reordering one component within its owning object.
    /// </summary>
    public const string C_SET_COMPONENT_INDEX = "scene/set-component-index";

    /// <summary>
    /// Identifies reordering one system within its owning scene.
    /// </summary>
    public const string C_SET_SYSTEM_INDEX = "scene/set-system-index";

    /// <summary>
    /// Identifies opening a scene from an explicit asset entry.
    /// </summary>
    public const string C_LOAD_SCENE_ASSET = "hierarchy/load-scene-asset";

    /// <summary>
    /// Identifies instantiation from an explicit prefab asset entry.
    /// </summary>
    public const string C_INSTANTIATE_PREFAB_ASSET = "hierarchy/instantiate-prefab-asset";

    /// <summary>
    /// Identifies assignment of a serialized property through the scene's authoring contract.
    /// </summary>
    public const string C_SET_PROPERTY = "scene/set-property";

    /// <summary>
    /// Identifies the rename action; business execution requires the new name argument.
    /// </summary>
    public const string C_RENAME = "hierarchy/rename";

    /// <summary>
    /// Identifies the create scene action.
    /// </summary>
    public const string C_CREATE_SCENE = "hierarchy/create-scene";

    /// <summary>
    /// Identifies the create game object action.
    /// </summary>
    public const string C_CREATE_GAME_OBJECT = "hierarchy/create-game-object";

    /// <summary>
    /// Identifies the create child action.
    /// </summary>
    public const string C_CREATE_CHILD = "hierarchy/create-child-game-object";

    /// <summary>
    /// Identifies the delete game object action.
    /// </summary>
    public const string C_DELETE_GAME_OBJECT = "hierarchy/delete-game-object";

    /// <summary>
    /// Identifies the set active scene action.
    /// </summary>
    public const string C_SET_ACTIVE_SCENE = "hierarchy/set-active-scene";

    /// <summary>
    /// Identifies the unload scene action.
    /// </summary>
    public const string C_UNLOAD_SCENE = "hierarchy/unload-scene";

    /// <summary>
    /// Identifies the save action.
    /// </summary>
    public const string C_SAVE = "editor/save";

    /// <summary>
    /// Identifies the add component action.
    /// </summary>
    public const string C_ADD_COMPONENT = "inspector/add-component";

    /// <summary>
    /// Identifies the add system action.
    /// </summary>
    public const string C_ADD_SYSTEM = "inspector/add-system";

    /// <summary>
    /// Identifies the remove component action.
    /// </summary>
    public const string C_REMOVE_COMPONENT = "inspector/remove-component";

    /// <summary>
    /// Identifies the remove system action.
    /// </summary>
    public const string C_REMOVE_SYSTEM = "inspector/remove-system";

    /// <summary>
    /// Identifies the reset component action.
    /// </summary>
    public const string C_RESET_COMPONENT = "inspector/reset-component";

    /// <summary>
    /// Identifies the reset system action.
    /// </summary>
    public const string C_RESET_SYSTEM = "inspector/reset-system";
}
