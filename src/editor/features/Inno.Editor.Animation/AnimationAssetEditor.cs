using System;
using Inno.Animation;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[AssetEditor(typeof(AnimationAsset))]
internal sealed class AnimationAssetEditor : AssetEditor
{
    /// <inheritdoc/>
    public override bool CanOpen(AssetEditorContext context)
        => !context.isDirectory && context.info?.persistentID is Guid id && id != Guid.Empty;

    /// <inheritdoc/>
    public override void Open(AssetEditorContext context)
    {
        if (context.info?.persistentID is not Guid id || id == Guid.Empty)
        {
            throw new InvalidOperationException("The Animation source is unavailable.");
        }
        EditorContext editor = context.editorContext;
        _ = editor.documents.Open(context.relativePath, id);
        editor.modules.Get<AnimationDocuments>().RequestOpen(id);
        _ = editor.actions.Execute(editor.actions.CreateRequest("editor/open-panel", AnimationDocuments.PANEL_ID));
    }
}
