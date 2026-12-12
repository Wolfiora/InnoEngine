using System;
using Avalonia.Controls;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Displays a borrowed preview handle while mounted and visible in an Editor window.
/// </summary>
public sealed class AvaloniaPreviewControl
{
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly IEditorPreviewService m_previews;
    private readonly AvaloniaViewport m_surface;
    private bool m_drawing;

    internal AvaloniaPreviewControl(
        AvaloniaPresentationContext presentation,
        IEditorInteractionHost interactions,
        IEditorPreviewService previews,
        string id
    ) {
        m_presentation = presentation;
        m_previews = previews;
        m_surface = new AvaloniaViewport(interactions, presentation, id) { IsHitTestVisible = false };
        m_surface.AttachedToVisualTree += (
            _,
            _
        ) => m_presentation.AttachPreview(this);
        m_surface.DetachedFromVisualTree += (
            _,
            _
        ) =>
        {
            m_presentation.DetachPreview(this);
            m_drawing = false;
        };
    }

    /// <summary>
    /// Gets or sets the borrowed handle. Clear it before releasing its source; handles from
    /// a retired device generation are not displayed.
    /// </summary>
    public EditorPreviewHandle handle { get; set; }

    /// <summary>
    /// Gets the mountable view for this preview.
    /// </summary>
    /// <typeparam name="TView">
    /// A presentation view type assignable from the preview surface, such as Avalonia's Control.
    /// </typeparam>
    /// <returns>
    /// The same view for the lifetime of this preview. Mount it in only one parent at a time.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The requested view type does not match the preview's presentation.
    /// </exception>
    public TView GetView<TView>()
        where TView : class
    {
        if (m_surface is TView view)
        {
            return view;
        }
        throw new InvalidOperationException("The requested view type is not supported by this preview.");
    }

    internal void Advance()
    {
        if (!m_previews.IsReady(handle) || !m_surface.IsEffectivelyVisible
            || TopLevel.GetTopLevel(m_surface) is not Window { IsVisible: true }
            || m_surface.Bounds.Width < 1 || m_surface.Bounds.Height < 1
        ) {
            if (m_drawing)
            {
                m_surface.ReleaseImage();
                m_drawing = false;
            }
            return;
        }
        m_surface.DrawPreview(size => m_previews.Draw(handle, size));
        m_drawing = true;
    }
}
