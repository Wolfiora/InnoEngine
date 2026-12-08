using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Shaders;

/// <summary>
/// Supplies preview geometry for a standalone raster graph in clip space.
/// </summary>
[ShaderPreviewProvider(CONTRACT)]
internal sealed class ShaderGraphRasterPreview : ShaderPreviewProvider
{
    internal const string CONTRACT = "inno.editor.shader-preview.clip-space";
    internal static readonly ShaderPassRoleID ROLE = new("preview");
    internal static readonly RenderDataChannelID CHANNEL = new(CONTRACT);

    /// <inheritdoc/>
    public override EditorViewportLayer CreateLayer(ShaderPreviewContext context)
    {
        var data = new RenderFrameData();
        data.Set(CHANNEL, context);
        return new EditorViewportLayer(CONTRACT, new RenderPipelineAsset { pipelineTypeId = CONTRACT }, data, 0);
    }
}
