using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_GROUP, transactional = true)]
internal sealed class GroupShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.GroupSelection(context);
}
