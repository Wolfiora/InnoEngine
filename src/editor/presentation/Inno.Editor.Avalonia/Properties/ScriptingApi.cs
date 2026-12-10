using Inno.Editor.Avalonia;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Aavalonia", "Inno.Editor.Avalonia", ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaEditorPanel), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaViewPanel<>), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaPreviewControl), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaPreviewControls), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(AvaloniaInspectorControls), ScriptingApiScope.Editor)]
