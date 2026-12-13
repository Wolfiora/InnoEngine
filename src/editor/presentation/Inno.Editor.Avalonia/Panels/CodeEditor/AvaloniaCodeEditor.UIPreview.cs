using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Inno.Editor.Interactions;
using Inno.Editor.UI;
using Inno.UI;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaCodeEditor
{
    private const int PREVIEW_WIDTH = 640;
    private const int PREVIEW_HEIGHT = 360;

    private readonly UIDocumentPreviewImage m_previewRenderer = new();

    private Bitmap? m_previewImage;

    private void UpdatePreviewAvailability(EditorDocumentContext? document)
    {
        PreviewCode.IsVisible = document is not null
                                && m_interactions.TryGetModule(out UIDocumentPreview? preview)
                                && preview is not null
                                && preview.CanCapture(document);
        if (!PreviewCode.IsVisible)
        {
            ClosePreview();
        }
    }

    private void QueuePreview()
    {
        Guid documentID = m_document;
        m_enqueue(() =>
        {
            if (m_disposed || m_document != documentID || FindDocument(documentID) is not { } document)
            {
                return;
            }
            FlushEdit();
            if (!m_interactions.TryGetModule(out UIDocumentPreview? preview) || preview is null)
            {
                return;
            }

            float density = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d);
            var options = new UIContextOptions(
                "Editor UI Document",
                (int)Math.Ceiling(PREVIEW_WIDTH * density),
                (int)Math.Ceiling(PREVIEW_HEIGHT * density),
                density
            );
            (UIRenderFrame? frame, var diagnostics) = preview.Capture(document, options);
            PreviewStatus.Text = string.Join(
                Environment.NewLine,
                diagnostics.Select(static entry => $"{entry.line}:{entry.column} {entry.code} {entry.message}")
            );
            if (frame is not null)
            {
                Bitmap image = m_previewRenderer.Render(frame, options.width, options.height);
                m_previewImage?.Dispose();
                m_previewImage = image;
                PreviewImage.Source = image;
            }
            PreviewResult.IsVisible = true;
        });
    }

    private void ClosePreview()
    {
        PreviewImage.Source = null;
        m_previewImage?.Dispose();
        m_previewImage = null;
        PreviewStatus.Text = string.Empty;
        PreviewResult.IsVisible = false;
    }
}
