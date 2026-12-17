using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting.Tests;

[EditorModule("tests.scripting-compilation-probe", order = 101)]
public sealed class ScriptingCompilationProbe : EditorModule
{
    public IEditorScriptCompilation? compilation { get; private set; }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
        => compilation = context.modules.Get<IEditorScriptCompilation>();
}
