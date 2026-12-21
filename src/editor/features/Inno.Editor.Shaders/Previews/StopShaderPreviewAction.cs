using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction("shader/preview-stop", description = "Releases a shader check and any associated render resources.")]
internal sealed class StopShaderPreviewAction(ShaderChecks checks) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
        => checks.Stop(context.clientID, context.argument);
}
