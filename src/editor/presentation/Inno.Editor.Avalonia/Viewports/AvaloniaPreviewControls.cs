using System;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Creates preview controls for the active Avalonia Editor session. Request this service
/// in an Editor extension constructor and mount its controls in the extension's view.
/// </summary>
public sealed class AvaloniaPreviewControls
{
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly Func<IEditorInteractionHost> m_interactions;
    private ulong m_nextID;

    internal AvaloniaPreviewControls(
        AvaloniaPresentationContext presentation,
        Func<IEditorInteractionHost> interactions
    ) {
        m_presentation = presentation;
        m_interactions = interactions;
    }

    /// <summary>
    /// Creates an unparented preview surface for use on the Editor owner thread.
    /// </summary>
    /// <param name="previews">
    /// The Editor preview service that produces the handles assigned to the control.
    /// </param>
    /// <returns>
    /// A passive view; the caller owns the service's preview handle and releases it separately.
    /// </returns>
    public AvaloniaPreviewControl Create(IEditorPreviewService previews)
    {
        ArgumentNullException.ThrowIfNull(previews);
        return new AvaloniaPreviewControl(m_presentation, m_interactions(), previews, $"plugin-preview-{++m_nextID}");
    }
}
