using Inno.Editor.Scene;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Scene", "Inno.Editor.Scene", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(SceneActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ScenePropertyAssignment), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ScenePropertyAssignments), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneTransformAssignment), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneObjectMove), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneMoveSource), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ScenePlacement), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneEditStatus), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneEditAvailability), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneEditBatch), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneEditResult), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneObjectDraft), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneObjectKind), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneObjectSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneTypeSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(SceneAssetSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ScenePropertySnapshot), ScriptingApiScope.Editor)]
