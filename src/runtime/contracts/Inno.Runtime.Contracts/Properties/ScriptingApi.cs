using Inno.Runtime.Contracts;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEngine.Runtime", "Inno.Runtime.Contracts", ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeModuleAttribute), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeModuleRequirement), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(EngineModule), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(EngineModuleAttribute), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(HostModule), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(HostModuleAttribute), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(IRuntimeModules), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeModule), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeContext), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeFrame), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(RuntimeFixedFrame), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(IRuntimeBackends), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(IRuntimeContent), ScriptingApiScope.Runtime)]
