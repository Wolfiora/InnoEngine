using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.COPY,
    transactional = true,
    description = "Copies the selected shader nodes to the shader clipboard."
)]
internal sealed class CopyShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, writes: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.CopySelection(context);
}
