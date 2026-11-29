using Inno.Build.Managed;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Build.Managed", "Inno.Build.Managed", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ManagedDeploymentID), ScriptingApiScope.Editor)]
