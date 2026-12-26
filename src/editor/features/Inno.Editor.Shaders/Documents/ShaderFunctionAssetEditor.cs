using System;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Editor.Shaders;

[AssetEditor(typeof(ShaderFunctionAsset))]
internal sealed class ShaderFunctionAssetEditor : AssetEditor
{
    /// <inheritdoc/>
    public override bool CanOpen(AssetEditorContext context)
        => !context.isDirectory && context.info?.persistentID is Guid id && id != Guid.Empty;

    /// <inheritdoc/>
    public override void Open(AssetEditorContext context)
    {
        if (context.info?.persistentID is not Guid id || id == Guid.Empty)
        {
            throw new InvalidOperationException("The ShaderSource file is unavailable.");
        }
        _ = context.editorContext.documents.Open(context.relativePath, id);
    }
}
