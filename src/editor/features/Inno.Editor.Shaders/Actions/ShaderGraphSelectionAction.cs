using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

internal abstract class ShaderGraphSelectionAction(
    ShaderDocuments owner,
    bool requiresNodes = true,
    bool writes = true,
    bool allowsOutputs = true
) : EditorAction<AssetFileEntry, ShaderGraphSelection>
{
    /// <summary>
    /// Gets the owning Shader document feature for the current action generation.
    /// </summary>
    protected ShaderDocuments documents { get; } = owner;

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderGraphSelection> context)
        => documents.QuerySelection(context.target, context.argument, requiresNodes, writes, allowsOutputs);
}
