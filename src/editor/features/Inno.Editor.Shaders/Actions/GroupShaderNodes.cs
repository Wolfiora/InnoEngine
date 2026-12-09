using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.GROUP,
    transactional = true,
    description = "Places the selected shader nodes in a new group."
)]
internal sealed class GroupShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.GroupSelection(context);
}
