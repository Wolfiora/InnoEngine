using System;
using System.Collections.Generic;
using Inno.Editor.Rendering;
using Inno.Rendering.Runtime;
using Inno.Scene;

namespace Inno.Editor.Scripting.Tests;

[EditorViewportContributorExtension("tests.preview-output", "inno.editor.viewport.game")]
public sealed class PreviewViewportContributor : EditorViewportContributor
{
    public static Dictionary<string, string> names { get; } = [];

    public override bool CanContribute(EditorViewportContext context)
        => context.viewportID.StartsWith("inno.editor.preview.", StringComparison.Ordinal);

    public override EditorViewportContribution Build(EditorViewportContext context)
    {
        names[context.viewportID] = context.content.GetValues<GameScene>()[0].name;
        return new EditorViewportContribution(new RenderFrameData());
    }
}
