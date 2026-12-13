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
    internal const string ROLE = "preview";
    private readonly RenderDataChannelID m_channel = new(CONTRACT);

    /// <inheritdoc/>
    public override EditorViewportLayer CreateLayer(ShaderPreviewContext context)
    {
        var data = new RenderFrameData();
        data.Set(m_channel, context);
        return new EditorViewportLayer(CONTRACT, new RenderPipelineAsset { pipelineTypeId = CONTRACT }, data, 0);
    }
}
