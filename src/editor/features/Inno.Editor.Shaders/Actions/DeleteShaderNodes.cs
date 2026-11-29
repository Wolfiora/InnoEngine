using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_DELETE,
    transactional = true,
    description = "Deletes the selected shader nodes and their connections."
)]
internal sealed class DeleteShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, requiresNodes: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.RemoveSelection(context, copy: false);
}
