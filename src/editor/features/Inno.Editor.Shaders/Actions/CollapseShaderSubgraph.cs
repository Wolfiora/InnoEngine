using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_COLLAPSE_SUBGRAPH,
    transactional = true,
    description = "Collapses the selected shader nodes into a new subgraph."
)]
internal sealed class CollapseShaderSubgraph(
    ShaderDocuments owner,
    AssetEditingModule browser
) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.QueryCollapse(context.target, context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.CollapseSelection(context, browser);
}
