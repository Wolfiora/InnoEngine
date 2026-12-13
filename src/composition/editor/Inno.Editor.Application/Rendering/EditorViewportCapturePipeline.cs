using System;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Application;

/// <summary>
/// Copies a completed viewport target into a host-owned readback texture; the host starts the readback at the next frame safety point.
/// </summary>
[RenderPipelineExtension(ID)]
internal sealed class EditorViewportCapturePipeline : RenderPipeline
{
    internal const string ID = "inno.editor.viewport-capture";
    private readonly RenderDataChannelID m_channel = new(ID);
    private readonly RenderPhaseID m_phase = new(ID);

    /// <inheritdoc/>
    public override void Build(RenderPipelineContext context)
    {
        if (!context.request.data.TryGet(m_channel, out EditorViewportCapture? capture)
            || capture?.descriptor is not RenderTextureDescriptor descriptor
            || !context.outputTexture.isValid
        ) {
            throw new InvalidOperationException("A viewport capture requires an offscreen target and a readback texture.");
        }
        RenderTextureHandle source = context.outputTexture;
        RenderTextureHandle destination = context.graph.ImportTexture("Viewport Capture", capture.texture, descriptor);
        ulong frame = context.frameIndex;
        context.graph
            .AddCopyPass(
                "Viewport Capture",
                m_phase,
                (source, destination, capture, frame),
                static (
                    textures,
                    pass
                ) =>
                {
                    pass.commands.CopyTexture(textures.source, textures.destination);
                    textures.capture.copiedFrame = textures.frame;
                }
            )
            .CopyTexture(source, destination)
            .HasSideEffect();
    }
}
