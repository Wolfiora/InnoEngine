using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_DELETE, transactional = true)]
internal sealed class DeleteShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, requiresNodes: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.RemoveSelection(context, copy: false);
}
