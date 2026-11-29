using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_REROUTE,
    transactional = true,
    description = "Inserts a reroute node on the selected shader connection."
)]
internal sealed class InsertShaderReroute(ShaderDocuments documents) : EditorAction<AssetFileEntry, ShaderRerouteCreation>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderRerouteCreation> context)
        => documents.QueryReroute(context.target, context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderRerouteCreation> context)
        => documents.CreateReroute(context);
}
