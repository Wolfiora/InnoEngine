using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_DUPLICATE,
    transactional = true,
    description = "Duplicates the selected shader nodes in place."
)]
internal sealed class DuplicateShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, allowsOutputs: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.DuplicateSelection(context);
}
