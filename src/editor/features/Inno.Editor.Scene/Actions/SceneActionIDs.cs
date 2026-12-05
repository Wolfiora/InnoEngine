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
    public const string C_LOAD_SCENE_ASSET = "scene/load-scene-asset";

    /// <summary>
    /// Identifies instantiation from an explicit prefab asset entry.
    /// </summary>
    public const string C_INSTANTIATE_PREFAB_ASSET = "scene/instantiate-prefab-asset";

    /// <summary>
    /// Identifies assignment of a serialized property through the scene's authoring contract.
    /// </summary>
    public const string C_SET_PROPERTY = "scene/set-property";

    /// <summary>
    /// Identifies the rename action; business execution requires the new name argument.
    /// </summary>
    public const string C_RENAME = "scene/rename";

    /// <summary>
    /// Identifies the create scene action.
    /// </summary>
    public const string C_CREATE_SCENE = "scene/create-scene";

    /// <summary>
    /// Identifies the create game object action.
    /// </summary>
    public const string C_CREATE_GAME_OBJECT = "scene/create-game-object";

    /// <summary>
    /// Identifies the create child action.
    /// </summary>
    public const string C_CREATE_CHILD = "scene/create-child-game-object";

    /// <summary>
    /// Identifies the delete game object action.
    /// </summary>
    public const string C_DELETE_GAME_OBJECT = "scene/delete-game-object";

    /// <summary>
    /// Identifies the set active scene action.
    /// </summary>
    public const string C_SET_ACTIVE_SCENE = "scene/set-active-scene";

    /// <summary>
    /// Identifies the unload scene action.
    /// </summary>
    public const string C_UNLOAD_SCENE = "scene/unload-scene";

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

    /// <summary>
    /// Identifies moving addressed objects beneath an explicit scene or parent through one history entry.
    /// </summary>
    public const string C_MOVE_GAME_OBJECTS = "scene/move-game-objects";

    /// <summary>
    /// Identifies moving one loaded scene to an explicit hierarchy index.
    /// </summary>
    public const string C_SET_SCENE_INDEX = "scene/set-scene-index";

    /// <summary>
    /// Identifies capturing one object subtree as a new prefab asset in an explicit asset directory.
    /// </summary>
    public const string C_SAVE_PREFAB_ASSET = "scene/save-prefab-asset";

    /// <summary>
    /// Identifies replacing an existing prefab asset with one object subtree while preserving its persistent identity.
    /// </summary>
    public const string C_OVERWRITE_PREFAB_ASSET = "scene/overwrite-prefab-asset";

    /// <summary>
    /// Identifies saving one loaded scene into an explicit asset directory and adopting that document path.
    /// </summary>
    public const string C_SAVE_SCENE_TO_DIRECTORY = "scene/save-scene-to-directory";

    /// <summary>
    /// Identifies duplicating GameObject subtrees with new identities.
    /// </summary>
    public const string C_DUPLICATE_GAME_OBJECT = "scene/duplicate-game-object";

    /// <summary>
    /// Identifies copying serialized component values onto components of the same type.
    /// </summary>
    public const string C_COPY_COMPONENT_VALUES = "scene/copy-component-values";

    /// <summary>
    /// Identifies applying ordered property assignments as one History entry.
    /// </summary>
    public const string C_SET_PROPERTIES = "scene/set-properties";

    /// <summary>
    /// Names the result value that reports the source-relative path written by a save action.
    /// </summary>
    public const string C_PATH_VALUE = "path";
}
