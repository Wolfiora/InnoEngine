using Inno.Editor.Rendering;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Scripting.Tests;

[EditorViewportContributorExtension("tests.edit-scene", "inno.editor.viewport.scene")]
public sealed class EditSceneContributor : EditorViewportContributor
{
    internal static int builds { get; private set; }

    public override bool CanContribute(EditorViewportContext context) => context.viewportID == "scene-view";

    public override EditorViewportContribution Build(EditorViewportContext context)
    {
        builds++;
        return new EditorViewportContribution(new RenderFrameData());
    }
}
