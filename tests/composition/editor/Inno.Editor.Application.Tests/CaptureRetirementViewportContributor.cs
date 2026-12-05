using System;
using System.Linq;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[EditorViewportContributorExtension(CaptureRetirementPipeline.C_CONTRIBUTOR_ID, "inno.editor.viewport.game")]
public sealed class CaptureRetirementViewportContributor : EditorViewportContributor
{
    public override bool CanContribute(EditorViewportContext context)
        => context.viewportID.StartsWith("inno.editor.preview.", StringComparison.Ordinal)
           && context.content.GetValues<GameScene>().Any(static scene => scene.name == "CaptureRetirement");

    public override EditorViewportContribution Build(EditorViewportContext context)
    {
        _ = context;
        return new EditorViewportContribution(
            new RenderFrameData(),
            new RenderPipelineAsset { pipelineTypeId = CaptureRetirementPipeline.C_ID }
        );
    }
}
