using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction("shader/check", description = "Checks an open shader asset and returns a revision-bound checkID.")]
internal sealed class CheckShaderAction(ShaderChecks checks) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
        => checks.Start(context.clientID, context.argument);
}
