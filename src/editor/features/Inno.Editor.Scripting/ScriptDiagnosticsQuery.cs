using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/diagnostics", description = "Reads diagnostics from the last project and plugin compilation.")]
internal sealed class ScriptDiagnosticsQuery(EditorScripting scripting) : EditorQuery<ScriptDiagnostic[]>
{
    /// <inheritdoc/>
    protected override ScriptDiagnostic[] Capture(EditorQueryContext context)
        => scripting.lastCompilation?.diagnostics.Skip(context.offset).Take(context.count).ToArray() ?? [];
}
