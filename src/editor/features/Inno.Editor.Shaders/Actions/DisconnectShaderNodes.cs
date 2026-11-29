using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_DISCONNECT,
    transactional = true,
    description = "Removes the connections of the selected shader nodes."
)]
internal sealed class DisconnectShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.DisconnectSelection(context);
}
