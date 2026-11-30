using Inno.Build;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Build", "Inno.Build", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(BuildSettings), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(BuildTargetID), ScriptingApiScope.Editor)]
