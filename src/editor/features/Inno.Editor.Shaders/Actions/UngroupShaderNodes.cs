using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_UNGROUP, transactional = true)]
internal sealed class UngroupShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, requiresNodes: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.UngroupSelection(context);
}
