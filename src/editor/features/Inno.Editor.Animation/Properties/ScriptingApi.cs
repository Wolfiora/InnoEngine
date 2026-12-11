using Inno.Editor.Animation;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Animation", "Inno.Editor.Animation", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(AnimationDocuments), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AnimationTrackEditor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AnimationEdit), ScriptingApiScope.Editor)]
