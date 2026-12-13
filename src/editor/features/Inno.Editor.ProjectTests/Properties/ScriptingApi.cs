using Inno.Editor.ProjectTests;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEditor.PlayMode", "Inno.Editor.ProjectTests", ScriptingApiScope.Editor)]

[assembly: ScriptingApiExport(typeof(EditorTestAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(PlayTestAttribute), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTestContext), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(PlayTestContext), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(TestAssert), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(TestFailedException), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTestSnapshot), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTestResult), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTestRun), ScriptingApiScope.Editor)]
[assembly: ScriptingApiExport(typeof(EditorTestCommand), ScriptingApiScope.Editor)]
