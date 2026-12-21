using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[EditorQuery("shader/diagnostics", description = "Reads the current compiler state and diagnostics for a check ID.")]
internal sealed class ShaderDiagnosticsQuery(ShaderChecks checks) : EditorQuery<Guid, ShaderCheckResult>
{
    /// <inheritdoc/>
    protected override ShaderCheckResult Capture(EditorQueryContext<Guid> context)
    {
        ShaderChecks.Check check = checks.Get(context.argument);
        return new ShaderCheckResult(check.snapshot.token, check.result!.state, check.result.diagnostics);
    }
}

internal sealed record ShaderCheckResult(
    Guid revision,
    EditorShaderCompilationState state,
    IReadOnlyList<ShaderDiagnostic> diagnostics
);
