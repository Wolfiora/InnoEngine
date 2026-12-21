using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction("shader/preview-render", description = "Renders the preview at the requested size.")]
internal sealed class RenderShaderPreviewAction(ShaderChecks checks) : EditorArgumentAction<ShaderPreviewSize>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<ShaderPreviewSize> context)
        => checks.Render(context.clientID, context.argument);
}
