using Inno.Runtime;
using Inno.Scripting.Api;

[assembly: ScriptingApiNamespace("InnoEngine.Core", "Inno.Runtime", ScriptingApiScope.Runtime)]

[assembly: ScriptingApiExport(typeof(Time), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(Random), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(SessionCoroutines), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(SessionSnapshots), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(TransformAnimationBindings), ScriptingApiScope.Runtime)]
[assembly: ScriptingApiExport(typeof(TransformAnimator), ScriptingApiScope.Runtime)]
