using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_PASTE, transactional = true)]
internal sealed class PasteShaderNodes(ShaderDocuments documents) : EditorAction<AssetFileEntry, ShaderGraphPaste>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderGraphPaste> context)
        => documents.QueryPaste(context.target, context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderGraphPaste> context)
        => documents.PasteGraph(context);
}
