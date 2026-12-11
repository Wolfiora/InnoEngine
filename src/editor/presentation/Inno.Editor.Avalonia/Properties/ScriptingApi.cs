using Inno.Editor.Avalonia;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Aavalonia", "Inno.Editor.Avalonia", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaEditorPanel), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaViewPanel<>), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaPreviewControl), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaPreviewControls), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaInspectorControls), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaStateGraph), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaStateGraphNode), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaStateGraphEdge), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaTimeline), ScriptingApiScope.Editor)]
