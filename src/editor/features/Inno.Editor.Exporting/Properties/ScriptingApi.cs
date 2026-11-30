using Inno.Editor.Exporting;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Exporting", "Inno.Editor.Exporting", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(BuildSettingsEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(BuildSettingsEdits), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(BuildSettingsActionIDs), ScriptingApiScope.Editor)]
