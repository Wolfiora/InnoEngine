using System;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting;

[EditorQuery("scripting/diagnostics", description = "Reads diagnostics from the last project and plugin compilation.")]
internal sealed class ScriptDiagnosticsQuery(EditorScripting scripting) : EditorQuery<ScriptDiagnosticPage>
{
    /// <inheritdoc/>
    protected override ScriptDiagnosticPage Capture(EditorQueryContext context)
    {
        ScriptCompilationResult? build = scripting.lastCompilation;
        return new ScriptDiagnosticPage(
            build?.buildID,
            build?.diagnostics.Skip(context.offset).Take(context.count).ToArray() ?? []
        );
    }
}

internal sealed record ScriptDiagnosticPage(
    Guid? buildID,
    ScriptDiagnostic[] diagnostics
);
