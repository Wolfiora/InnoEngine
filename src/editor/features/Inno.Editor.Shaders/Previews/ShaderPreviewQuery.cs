using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorQuery("shader/preview-state", description = "Reads the output and status of the checked shader preview.")]
internal sealed class ShaderPreviewQuery(ShaderChecks checks) : EditorQuery<Guid, ShaderPreviewState>
{
    /// <inheritdoc/>
    protected override ShaderPreviewState Capture(EditorQueryContext<Guid> context)
    {
        ShaderChecks.Check check = checks.Get(context.argument);
        return new ShaderPreviewState(check.handle.isValid, check.handle.pixelWidth, check.handle.pixelHeight, check.message);
    }
}

internal sealed record ShaderPreviewState(
    bool ready,
    int width,
    int height,
    string message
);
