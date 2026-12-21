using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction("shader/preview-start", description = "Prepares the compiled shader check for preview.")]
internal sealed class StartShaderPreviewAction(ShaderChecks checks) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
        => checks.Preview(context.clientID, context.argument);
}
