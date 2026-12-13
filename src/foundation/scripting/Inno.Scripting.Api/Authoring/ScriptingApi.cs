using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Authoring", "Inno.Scripting.Api", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringCommand), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringQuery), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringImporter), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AuthoringSource), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IAuthoringHandler), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IAuthoringImporter), ScriptingApiScope.Editor)]
