using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Application.Tests;

[RenderPipelineExtension(C_ID)]
public sealed class CaptureRetirementPipeline : RenderPipeline
{
    internal const string C_ID = "tests.editor.capture-retirement";
    internal const string C_CONTRIBUTOR_ID = "tests.editor.capture-retirement";

    public override void Build(RenderPipelineContext context)
    {
        RasterPassBuilder pass = context.graph.AddRasterPass(
            "Preview capture fixture",
            new RenderPhaseID(C_ID),
            0,
            static (
                _,
                _
            ) => {}
        );
        if (context.outputTexture.isValid)
        {
            pass.UseColorAttachment(
                context.outputTexture,
                0,
                RenderLoadAction.Clear,
                RenderStoreAction.Store,
                new RenderClearColor(0f, 0f, 0f, 0f)
            );
        }
        else
        {
            pass.ClearPresentationTarget(default).HasSideEffect();
        }
    }
}
