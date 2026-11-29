using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_CUT,
    transactional = true,
    description = "Copies the selected shader nodes to the shader clipboard and removes them from the graph."
)]
internal sealed class CutShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.RemoveSelection(context, copy: true);
}
