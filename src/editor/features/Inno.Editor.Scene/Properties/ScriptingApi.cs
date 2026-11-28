using Inno.Editor.Scene;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Scene", "Inno.Editor.Scene", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(IEditorSceneWorkspace), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneEdits), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ScenePropertyAssignment), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneTransformAssignment), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneHierarchyEdit), ScriptingApiScope.Editor)]
