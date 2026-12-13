using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class TrackInspectorContent : ContentControl, IDisposable
{
    private readonly AvaloniaContentControls m_contentControls = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly Func<DragEventArgs, Guid?> m_resolveDrag;
    private Action<EditorPanelContent>? m_build;
    private EditorPanelContent? m_panelContent;

    internal TrackInspectorContent(
        IEditorInteractionHost interactions,
        Func<DragEventArgs, Guid?> resolveDrag,
        Action<EditorPanelContent> build
    ) {
        m_interactions = interactions;
        m_resolveDrag = resolveDrag;
        m_build = build;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_build = null;
        Retire();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Retire();
    }

    internal void Advance()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            Retire();
            return;
        }
        if (m_panelContent is null && m_build is { } build)
        {
            var content = new EditorPanelContent();
            try
            {
                build(content);
                content.Complete();
                Content = m_contentControls.Create(content, m_interactions, m_resolveDrag);
                m_panelContent = content;
            }
            catch (Exception error)
            {
                m_panelContent = content;
                ShowFailure(error);
            }
        }
        try
        {
            m_panelContent?.Advance();
        }
        catch (Exception error)
        {
            ShowFailure(error);
        }
    }

    private void ShowFailure(Exception error)
    {
        Trace.TraceError("Animation track content failed: {0}", error);
        m_build = null;
        Retire();
        Content = new TextBlock
        {
            Text = "This animation track view could not be displayed.",
            Classes = { "secondary" },
            TextWrapping = TextWrapping.Wrap
        };
    }

    private void Retire()
    {
        EditorPanelContent? content = m_panelContent;
        m_panelContent = null;
        try
        {
            Content = null;
        }
        catch (Exception error)
        {
            Trace.TraceError("Animation track content could not be detached: {0}", error);
        }
        try
        {
            content?.Retire();
        }
        catch (Exception error)
        {
            Trace.TraceError("Animation track content could not be retired: {0}", error);
        }
    }
}
