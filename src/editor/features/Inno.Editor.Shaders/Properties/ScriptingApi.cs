using Inno.Editor.Shaders;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Shaders", "Inno.Editor.Shaders", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(MaterialDocuments), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(MaterialActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderParameterPresentation), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderPreviewProviderAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderPreviewProvider), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderPreviewContext), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderGraphDefinitions), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderDocuments), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderDocument), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderGraphInspection), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderGraphSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderGraphEdit), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderNodeCreation), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(ShaderOutputCreation), ScriptingApiScope.Editor)]
