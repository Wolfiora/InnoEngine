using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_CUT, transactional = true)]
internal sealed class CutShaderNodes(ShaderDocuments owner) : ShaderGraphSelectionAction(owner)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.RemoveSelection(context, copy: true);
}
