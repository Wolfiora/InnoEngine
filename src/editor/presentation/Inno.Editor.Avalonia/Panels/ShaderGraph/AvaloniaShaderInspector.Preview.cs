using System;
using Avalonia.Controls;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector
{
    private readonly AvaloniaViewport m_preview;
    private bool m_previewActive;

    private void PreparePreview()
    {
        PreviewSection.IsVisible = true;
        EditorActionResult result = m_checkedCompiler!.PreparePreview(m_checkClient!, m_checkOwner);
        m_previewActive = result.succeeded;
        PreviewPlaceholder.IsVisible = !result.succeeded;
        PreviewPlaceholder.Text = result.message;
        PreviewSurface.IsVisible = result.succeeded;
    }

    private void AdvancePreview()
    {
        if (!m_previewActive || m_checkedCompiler is not { } compiler || !DraftPreview.IsEffectivelyVisible
            || TopLevel.GetTopLevel(m_preview) is not { } root || m_preview.Bounds.Width < 1 || m_preview.Bounds.Height < 1
        ) {
            return;
        }
        double scale = root.RenderScaling;
        (bool succeeded, string message) = compiler.RenderPreview(
            m_checkClient!,
            m_checkOwner,
            Math.Clamp((int)Math.Ceiling(m_preview.Bounds.Width * scale), 1, 2048),
            Math.Clamp((int)Math.Ceiling(m_preview.Bounds.Height * scale), 1, 2048)
        );
        if (succeeded)
        {
            m_preview.DrawPreview(size => compiler.Draw(m_checkOwner, size));
        }
        else
        {
            ReleasePreviewTarget();
        }
        PreviewStatus.Text = message;
        PreviewStatus.IsVisible = message.Length > 0;
    }

    private void ClearPreview()
    {
        ReleasePreviewTarget();
        PreviewPlaceholder.Text = "Check the draft to render a preview";
        PreviewPlaceholder.IsVisible = true;
        PreviewSurface.IsVisible = false;
        PreviewStatus.IsVisible = false;
    }

    private void ReleasePreviewTarget()
    {
        if (!m_previewActive) return;
        m_preview.ReleaseImage();
        m_previewActive = false;
    }
}
