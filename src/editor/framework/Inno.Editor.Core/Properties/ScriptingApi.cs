using Inno.Editor.Core;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.Core", "Inno.Editor.Core", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorKeyboardPolicy), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorFrame), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatisticID), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatisticGroupID), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorStatistic), ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorDisplayNames), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTimelineKey), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorTextLanguage), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorTextLanguageProvider), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorTextSemanticLanguage), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorTextSemanticRevision), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextAnalysis), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextRange), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextSpan), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextStyle), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextSymbol), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextDiagnostic), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextCompletion), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTextEdit), ScriptingApiScope.Editor)]
