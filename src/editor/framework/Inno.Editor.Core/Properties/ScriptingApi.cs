using Inno.Editor.Core;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Core", "Inno.Editor.Core", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorKeyboardPolicy), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorFrame), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatisticID), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatisticGroupID), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatistic), ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorDisplayNames), ScriptingApiScope.Editor)]
