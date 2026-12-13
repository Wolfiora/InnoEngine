using System;
using System.Runtime.InteropServices;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Shaders;

/// <summary>
/// Draws a clip-space quad using an isolated draft artifact and its material defaults.
/// </summary>
[RenderPipelineExtension(ShaderGraphRasterPreview.CONTRACT)]
internal sealed class ShaderGraphRasterPreviewPipeline : RenderPipeline
{
    private readonly RenderPhaseID m_phase = new(ShaderGraphRasterPreview.CONTRACT);
    private readonly ShaderContractID m_contract = new(ShaderGraphRasterPreview.CONTRACT);

    private readonly RenderVertexLayout m_layout = new(
        [new RenderVertexAttribute(RenderVertexSemantic.Position, RenderVertexFormat.Float2)]
    );

    private readonly RenderBufferUploadDescriptor m_upload;

    private readonly byte[] m_vertices = MemoryMarshal.AsBytes<float>([
        -0.75f, -0.75f, 0.75f, -0.75f, 0.75f, 0.75f,
        -0.75f, -0.75f, 0.75f, 0.75f, -0.75f, 0.75f
    ]).ToArray();

    /// <summary>
    /// Creates the upload descriptor for this pipeline's vertex layout.
    /// </summary>
    public ShaderGraphRasterPreviewPipeline()
    {
        m_upload = new RenderBufferUploadDescriptor(m_layout.stride, RenderBufferUsage.Vertex, m_layout);
    }

    /// <inheritdoc/>
    public override void Build(RenderPipelineContext context)
    {
        if (!context.outputTexture.isValid
            || !context.request.data.TryGet(new RenderDataChannelID(ShaderGraphRasterPreview.CONTRACT), out ShaderPreviewContext? preview)
            || preview is null
        ) {
            throw new InvalidOperationException("A raster draft preview requires an offscreen target and preview inputs.");
        }

        if (!context.resourceService.TryResolveMaterialArtifact(
            preview.resourceID,
            preview.artifact,
            preview.material,
            m_contract,
            new ShaderPassRoleID(ShaderGraphRasterPreview.ROLE),
            ShaderProgramKind.Raster,
            m_layout,
            null,
            preview.diagnostics,
            out RenderMaterialPass? material
        ) || material is null
        ) {
            return;
        }
        RenderBufferSlice vertices = context.uploads.UploadBuffer(m_upload, m_vertices, "Raster Draft Preview");
        context.graph.AddRasterPass(
            "Raster Draft Preview",
            m_phase,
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
