using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_FORMAT, transactional = true)]
internal sealed class FormatShaderGraph(ShaderDocuments owner) : ShaderGraphSelectionAction(owner, requiresNodes: false)
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.FormatGraph(context);
}
