using System;
using Inno.Assets.Pipeline;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Assets;

[AssetEditor(typeof(ScriptSourceAsset))]
internal sealed class CSharpSourceAssetEditor : AssetEditor
{
    /// <inheritdoc/>
    public override bool CanOpen(AssetEditorContext context)
        => !context.isDirectory && context.info?.persistentID is Guid id && id != Guid.Empty;

    /// <inheritdoc/>
    public override void Open(AssetEditorContext context)
    {
        if (context.info?.persistentID is not Guid id || id == Guid.Empty)
        {
            throw new InvalidOperationException("The C# source file is unavailable.");
        }
        _ = context.editorContext.documents.Open(context.relativePath, id);
    }
}
