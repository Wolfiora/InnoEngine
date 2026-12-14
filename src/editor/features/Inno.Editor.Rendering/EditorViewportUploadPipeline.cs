using System;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

[RenderPipelineExtension(ID)]
internal sealed class EditorViewportUploadPipeline : RenderPipeline
{
    internal const string ID = "inno.editor.viewport-upload";
    internal static readonly RenderDataChannelID CHANNEL = new(ID);
    private static readonly RenderPhaseID PHASE = new(ID);

    /// <inheritdoc/>
    public override void Build(RenderPipelineContext context)
    {
        if (!context.request.data.TryGet(CHANNEL, out Image? image) || image is null || !context.outputTexture.isValid)
        {
            throw new InvalidOperationException("A viewport upload requires an image and an offscreen target.");
        }
        PersistentTextureHandle texture = context.resourceService.AcquireTexture(
            new RenderPersistentResourceID(image.viewportID),
            image.revision,
            image.descriptor,
            [image.pixels],
            "Execution viewport"
        );
        RenderTextureHandle source = context.graph.ImportTexture("Execution viewport", texture, image.descriptor);
        context.graph
            .AddCopyPass(
                "Upload execution viewport",
                PHASE,
                (source, destination: context.outputTexture),
                static (
                    textures,
                    pass
                ) => pass.commands.CopyTexture(textures.source, textures.destination)
            )
            .CopyTexture(source, context.outputTexture)
            .HasSideEffect();
    }

    internal sealed record Image(
        string viewportID,
        long revision,
        RenderTextureDescriptor descriptor,
        RenderTextureSubresourceData pixels
    );
}
