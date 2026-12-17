using System;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaAssetWorkspace(
    IEditorInteractionHost interactions,
    Guid typeID,
    Func<DragEventArgs, Guid?> resolveAssetDrag
) : ContentControl
{
    private CancellationTokenSource? m_binding;

    /// <inheritdoc/>
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        if (!interactions.TryGetModule(out DataAssetDocuments? documents) || documents is null)
        {
            return;
        }
        m_binding = new CancellationTokenSource();
        CancellationToken token = m_binding.Token;
        try
        {
            object? selected = interactions.selection.selectedTarget;
            Guid[] ids = selected switch
            {
                AssetFileEntry { isDirectory: false } file => [file.identity.persistentID],
                AssetObject asset => [asset.identity.persistentID],
                GameBehavior or GameObject when interactions.TryGetModule(out SceneEdits? edits) && edits is not null
                    => await edits.GetElementAssetsAsync(
                        EditorObjectReference.Capture((Inno.Core.Identity.IdentityObject)selected),
                        token
                    ),
                _ => []
            };
            if (token.IsCancellationRequested)
            {
                return;
            }
            AssetPath path = documents.ResolveEditorPath(typeID, ids);
            if (!path.isValid)
            {
                return;
            }
            Guid id = documents.Open(path);
            Content = new AvaloniaAssetEditor(
                (
                    input,
                    cancellationToken
                ) => documents.PresentAsync(id, input, cancellationToken),
                documents.ReadImage,
                resolveAssetDrag,
                () => documents.GetRevision(id)
            );
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A new selection owns the panel.
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            if (!token.IsCancellationRequested)
            {
                Content = new TextBlock { Text = error.Message };
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        m_binding?.Cancel();
        m_binding?.Dispose();
        m_binding = null;
        Content = null;
        base.OnDetachedFromVisualTree(args);
    }
}
