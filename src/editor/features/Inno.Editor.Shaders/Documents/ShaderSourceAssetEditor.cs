using System;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[AssetEditor(typeof(ShaderAsset))]
internal sealed class ShaderSourceAssetEditor : AssetEditor
{
    /// <inheritdoc/>
    public override bool CanOpen(AssetEditorContext context)
        => !context.isDirectory && context.info?.persistentID is Guid id && id != Guid.Empty;

    /// <inheritdoc/>
    public override void Open(AssetEditorContext context)
    {
        if (context.info?.persistentID is not Guid id || id == Guid.Empty)
        {
            throw new InvalidOperationException("The shader source is unavailable.");
        }
        _ = context.editorContext.documents.Open(context.relativePath, id);
    }
}
