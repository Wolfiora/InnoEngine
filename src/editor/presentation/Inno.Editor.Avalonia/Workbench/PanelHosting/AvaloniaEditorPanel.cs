using System;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Hosts one Avalonia view per visible interval of an interactive Editor panel.
/// </summary>
/// <remarks>
/// Declare <see cref="EditorPanelAttribute"/> on the panel and optionally use <see cref="IconAttribute"/> for its icon.
/// Own external subscriptions in the view
/// and release them in <see cref="IDisposable.Dispose"/>. Views cannot register plugin-owned
/// Avalonia properties or routed events because those registrations can retain a retired assembly.
/// </remarks>
public abstract class AvaloniaEditorPanel : EditorPanel
{
    private Decorator? m_host;

    /// <summary>
    /// Creates an Avalonia panel that participates in the shared Editor panel lifecycle.
    /// </summary>
    protected AvaloniaEditorPanel() {}

    internal virtual AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Right;

    internal Decorator? host => m_host;

    /// <inheritdoc/>
    protected sealed override void OnOpen(EditorContext context)
    {
        Track(GetType());
        Control view = CreateControl(context);
        if (view.Parent is not null || TopLevel.GetTopLevel(view) is not null)
        {
            throw new InvalidOperationException("An editor panel requires an unparented view.");
        }
        try
        {
            Track(view.GetType());
            m_host = new Decorator { Child = view };
        }
        catch
        {
            (view as IDisposable)?.Dispose();
            throw;
        }

        void Track(Type type)
        {
            if (type.Assembly.IsCollectible)
            {
                context.modules.Get<AvaloniaViewRetirement>().TrackRetirement(type.Assembly);
            }
        }
    }

    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context)
    {
        if (m_host?.Child is { } view)
        {
            DrawControl(view);
        }
    }

    /// <inheritdoc/>
    protected sealed override void OnClose(EditorContext context)
    {
        Decorator? host = m_host;
        m_host = null;
        Control? view = host?.Child;
        if (host is not null)
        {
            if (host.FindAncestorOfType<EditorWorkbench>() is { } workbench)
            {
                workbench.MoveFocusOutsidePluginPanel(host);
            }
            else if (TopLevel.GetTopLevel(host) is { } floating)
            {
                _ = floating.Focus();
            }
            // Detach the visual before unload clears Avalonia's metadata for the concrete view type.
            host.Child = null;
        }
        (view as IDisposable)?.Dispose();
    }

    internal abstract Control CreateControl(EditorContext context);

    internal virtual void DrawControl(Control view) {}
}
