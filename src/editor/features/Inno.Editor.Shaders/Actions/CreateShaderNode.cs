using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_CREATE_NODE,
    transactional = true,
    description = "Creates a shader node of the requested definition in the open shader graph."
)]
internal sealed class CreateShaderNode(ShaderDocuments documents) : EditorAction<AssetFileEntry, ShaderNodeCreation>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderNodeCreation> context)
        => documents.QueryNodeCreation(context.target, context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderNodeCreation> context)
        => documents.CreateNode(context);
}
