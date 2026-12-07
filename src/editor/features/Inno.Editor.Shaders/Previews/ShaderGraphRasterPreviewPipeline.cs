using System;
using System.Runtime.InteropServices;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Shaders;

/// <summary>
/// Draws a clip-space quad using an isolated draft artifact and its material defaults.
/// </summary>
[RenderPipelineExtension(ShaderGraphRasterPreview.C_CONTRACT)]
internal sealed class ShaderGraphRasterPreviewPipeline : RenderPipeline
{
    private static readonly RenderPhaseID PHASE = new(ShaderGraphRasterPreview.C_CONTRACT);
    private static readonly ShaderContractID CONTRACT = new(ShaderGraphRasterPreview.C_CONTRACT);

    private static readonly RenderVertexLayout LAYOUT = new(
        [new RenderVertexAttribute(RenderVertexSemantic.Position, RenderVertexFormat.Float2)]
    );

    private static readonly RenderBufferUploadDescriptor UPLOAD = new(LAYOUT.stride, RenderBufferUsage.Vertex, LAYOUT);

    private static readonly byte[] VERTICES = MemoryMarshal.AsBytes<float>([
        -0.75f, -0.75f, 0.75f, -0.75f, 0.75f, 0.75f,
        -0.75f, -0.75f, 0.75f, 0.75f, -0.75f, 0.75f
    ]).ToArray();

    /// <inheritdoc/>
    public override void Build(RenderPipelineContext context)
    {
        if (!context.outputTexture.isValid
            || !context.request.data.TryGet(ShaderGraphRasterPreview.CHANNEL, out ShaderPreviewContext? preview)
            || preview is null
        ) {
            throw new InvalidOperationException("A raster draft preview requires an offscreen target and preview inputs.");
        }

        if (!context.resourceService.TryResolveMaterialArtifact(
            preview.resourceID,
            preview.artifact,
            preview.material,
            CONTRACT,
            ShaderGraphRasterPreview.ROLE,
            ShaderProgramKind.Raster,
            LAYOUT,
            null,
            preview.diagnostics,
            out RenderMaterialPass? material
        ) || material is null
        ) {
            return;
        }
        RenderBufferSlice vertices = context.uploads.UploadBuffer(UPLOAD, VERTICES, "Raster Draft Preview");
        context.graph.AddRasterPass(
            "Raster Draft Preview",
            PHASE,
            (material, vertices),
            static (
                draw,
                pass
            ) =>
            {
                draw.material.Bind(pass.commands);
                pass.commands.BindVertexBuffer(draw.vertices);
                pass.commands.Draw(draw.vertices.elementCount);
            }
        ).UseColorAttachment(
            context.outputTexture,
            0,
            RenderLoadAction.Clear,
            clearColor: new RenderClearColor(0.12f, 0.12f, 0.12f)
        );
    }
}
