using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Hosts one Avalonia view per visible interval of an interactive Editor panel.
/// </summary>
/// <remarks>
/// Declare <see cref="EditorPanelAttribute"/> on the panel. Own external subscriptions in the view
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

    /// <summary>
    /// Gets the optional Avalonia path data used for the panel tab and tool window button.
    /// </summary>
    protected virtual string? iconPath => null;

    internal string? panelIconPath => iconPath;

    internal virtual AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Right;

    internal virtual string panelGlyph => EditorIcons.INNO;

    internal Decorator? host => m_host;

    /// <inheritdoc/>
    protected sealed override void OnOpen(EditorContext context)
    {
        TrackRetirement(GetType().Assembly);
        Control view = CreateControl(context);
        TrackRetirement(view.GetType().Assembly);
        m_host = new Decorator { Child = view };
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

    private static void TrackRetirement(Assembly assembly)
    {
        if (AssemblyLoadContext.GetLoadContext(assembly) is not { IsCollectible: true } loadContext)
        {
            return;
        }
        loadContext.Unloading -= RetirePresentation;
        loadContext.Unloading += RetirePresentation;
    }

    private static void RetirePresentation(AssemblyLoadContext loadContext)
    {
        List<Type> types = [];
        foreach (Assembly assembly in loadContext.Assemblies)
        {
            AssetLoader.InvalidateAssemblyCache(assembly.GetName().Name!);
            types.AddRange(GetControlTypes(assembly));
        }
        if (types.Count == 0)
        {
            return;
        }

        ClearPropertyMetadata(types, loadContext.Name);

        // Queued visual work can look up metadata again after synchronous detachment. Keep weak
        // references so the dispatcher cannot hold a collectible generation during shutdown.
        WeakReference<Type>[] retiredTypes = types.Select(static type => new WeakReference<Type>(type)).ToArray();
        string? contextName = loadContext.Name;
        Dispatcher.UIThread.Post(
            () => ClearPropertyMetadata(
                retiredTypes.Select(static reference => reference.TryGetTarget(out Type? type) ? type : null).OfType<Type>(),
                contextName
            ),
            DispatcherPriority.Background
        );
    }

    private static void ClearPropertyMetadata(
        IEnumerable<Type> types,
        string? contextName
    ) {
        if (!AvaloniaPropertyRegistry.Instance.UnregisterByModule(types))
        {
            throw new InvalidOperationException($"Failed to retire Avalonia property metadata for '{contextName}'.");
        }
    }

    private static IEnumerable<Type> GetControlTypes(Assembly assembly)
    {
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            types = exception.Types;
        }
        return types.OfType<Type>().Where(static type => type.IsSubclassOf(typeof(AvaloniaObject)));
    }
}
