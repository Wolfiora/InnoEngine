using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorMenu(SceneActionIDs.C_CREATE_SCENE, HierarchyInteractionIDs.C_AREA, "Create/Scene", order: 300)]
[EditorMenu(SceneActionIDs.C_LOAD_SCENE_ASSET, HierarchyInteractionIDs.C_FILE_BROWSER_AREA, "Load", order: 40)]
[EditorMenu(SceneActionIDs.C_INSTANTIATE_PREFAB_ASSET, HierarchyInteractionIDs.C_FILE_BROWSER_AREA, "Instantiate", order: 40)]
[EditorMenu(SceneActionIDs.C_CREATE_GAME_OBJECT, HierarchyInteractionIDs.C_AREA, "Create/Empty GameObject", order: 200)]
[EditorMenu(SceneActionIDs.C_CREATE_CHILD, HierarchyInteractionIDs.C_AREA, "Create/Empty Child", order: 100)]
[EditorMenu(SceneActionIDs.C_DELETE_GAME_OBJECT, HierarchyInteractionIDs.C_AREA, "Delete", order: 300)]
[EditorShortcut(SceneActionIDs.C_DELETE_GAME_OBJECT, HierarchyInteractionIDs.C_AREA, KeyCode.Delete)]
[EditorMenu(SceneActionIDs.C_SET_ACTIVE_SCENE, HierarchyInteractionIDs.C_AREA, "Set Active Scene", order: 100)]
[EditorMenu(SceneActionIDs.C_UNLOAD_SCENE, HierarchyInteractionIDs.C_AREA, "Unload", order: 400, separatorBefore: true)]
[EditorShortcut(SceneActionIDs.C_UNLOAD_SCENE, HierarchyInteractionIDs.C_AREA, KeyCode.Delete)]
[EditorMenu(SceneActionIDs.C_SAVE, HierarchyInteractionIDs.C_MAIN_MENU_AREA, "File/Save", order: 100)]
[EditorShortcut(SceneActionIDs.C_SAVE, KeyCode.S, primary: true)]
[EditorMenu(HierarchyInteractionIDs.C_RENAME_INPUT, HierarchyInteractionIDs.C_AREA, "Rename", order: 200)]
[EditorShortcut(HierarchyInteractionIDs.C_RENAME_INPUT, HierarchyInteractionIDs.C_AREA, KeyCode.F2)]
internal sealed class HierarchyActionBindings;
