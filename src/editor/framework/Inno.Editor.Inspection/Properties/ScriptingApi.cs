using Inno.Editor.Inspection;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Inspection", "Inno.Editor.Inspection", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(InspectionMetadata), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(InspectionPropertyState), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IInspectionPropertyEditService), ScriptingApiScope.Editor)]
