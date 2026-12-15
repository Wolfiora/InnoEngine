using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting.Tests;

[EditorModule("tests.scripting-compilation-probe", order = 101)]
public sealed class ScriptingCompilationProbe : EditorModule
{

    public static IEditorScriptCompilation? compilation { get; private set; }

    public static void Reset() => compilation = null;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        IEditorScriptCompilation scripting = context.modules.Get<IEditorScriptCompilation>();
        compilation = scripting;
    }
}
