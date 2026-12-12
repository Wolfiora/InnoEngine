using Inno.Editor.PlayMode;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.PlayMode", "Inno.Editor.PlayMode", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorPlayModeState), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorPlayMode), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPlayModeSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorInputMonitor), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorInputActionReading), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorRuntimeInput), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorFrameStep), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorRunUntil), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorRunUntilComparison), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPlayModeEnter), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorRuntimeInputKind), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewActionIDs), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewStart), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewRender), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewCapture), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewCaptureState), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewInitializer), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorPreviewSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(IEditorPreviewSessions), ScriptingApiScope.Editor)]
