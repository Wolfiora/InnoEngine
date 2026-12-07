using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Styling;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Controls.DeferredContentControl;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Dock.Serializer.SystemTextJson;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaWorkbenchDock
{
    private const string C_SCENE = "Scene";
    private const string C_GAME = "Game";

    private static readonly AttachedProperty<IDataTemplate?> VIEWPORT_TEMPLATE_PROPERTY = AvaloniaProperty
        .RegisterAttached<AvaloniaWorkbenchDock, DeferredContentControl, IDataTemplate?>("ViewportTemplate");

    private readonly DockControl m_control;
    private readonly Factory m_factory = new();
    private readonly DockSerializer m_serializer = new();
    private IRootDock m_root;
    private string m_saved = string.Empty;
    private long m_lastCapture;
    private bool m_retiring;

    static AvaloniaWorkbenchDock()
    {
        VIEWPORT_TEMPLATE_PROPERTY.Changed.AddClassHandler<DeferredContentControl>((
            presenter,
            change
        ) =>
        {
            if (change.OldValue is IDataTemplate previous)
            {
                presenter.DataTemplates.Remove(previous);
            }
            if (change.NewValue is IDataTemplate current)
            {
                presenter.DataTemplates.Add(current);
            }
        });
    }

    internal AvaloniaWorkbenchDock(
        DockControl control,
        AvaloniaPlatformWindow window,
        AvaloniaViewport scene,
        AvaloniaViewport game
    ) {
        m_control = control;
        var content = new FuncDataTemplate<Document>((
            document,
            _
        ) => document?.Id switch
        {
            C_SCENE => scene,
            C_GAME => game,
            _ => null
        });
        m_control.Styles.Add(CreateViewportContentStyle(content));
        m_factory.DefaultHostWindowLocator = () =>
        {
            var host = new HostWindow { ShowInTaskbar = false };
            host.Classes.Add("editor-workbench");
            host.Styles.Add(CreateViewportContentStyle(content));
            host.Closing += OnFloatingWindowClosing;
            window.TrackFloatingWindow(host);
            return host;
        };
        m_control.Factory = m_factory;
        m_control.InitializeLayout = true;
        m_root = CreateLayout(gameSelected: false);
        m_control.AttachedToVisualTree += (
            _,
            _
        ) =>
        {
            if (!m_retiring && m_control.Layout is null)
            {
                m_control.Layout = m_root;
            }
        };
    }

    internal bool gameSelected => MainTabs().ActiveDockable?.Id == C_GAME;

    internal void SetViewportOpen(
        bool game,
        bool open,
        bool focus
    ) {
        if (m_control.Layout is null)
        {
            return;
        }
        string id = game ? C_GAME : C_SCENE;
        IDockable? viewport = m_factory.FindDockable(m_root, item => item.Id == id);
        if (open && viewport is null && m_root.HiddenDockables is { } hidden)
        {
            viewport = hidden.FirstOrDefault(item => item.Id == id);
            if (viewport is not null)
            {
                m_factory.RestoreDockable(viewport);
                if (viewport.Owner is null)
                {
                    m_factory.AddDockable(MainTabs(), viewport);
                }
            }
        }
        if (viewport is null)
        {
            return;
        }
        if (!open)
        {
            IDock tabs = MainTabs();
            if (viewport.Owner is IDock owner && owner != tabs)
            {
                m_factory.MoveDockable(owner, tabs, viewport, tabs.ActiveDockable);
            }
            m_factory.HideDockable(viewport);
        }
        else if (focus)
        {
            m_factory.SetActiveDockable(viewport);
            if (viewport.Owner is IDock owner)
            {
                m_factory.SetFocusedDockable(owner, viewport);
            }
        }
    }

    internal void Restore(AvaloniaWorkbenchLayout saved)
    {
        m_root = string.IsNullOrEmpty(saved.dockLayout)
                 ? CreateLayout(saved.gameView)
                 : m_serializer.Deserialize<IRootDock>(saved.dockLayout)
                   ?? throw new FormatException("The viewport docking layout does not have a root.");
        if (m_control.Layout is not null)
        {
            m_control.Layout = m_root;
        }
    }

    internal string Capture(bool force)
    {
        if (force || m_saved.Length == 0 || Stopwatch.GetElapsedTime(m_lastCapture) >= TimeSpan.FromMilliseconds(500))
        {
            if (m_root.Windows is { } windows)
            {
                foreach (IDockWindow window in windows)
                {
                    window.Save();
                }
            }
            // The workbench settings document stores one key/value pair per line.
            m_saved = m_serializer.Serialize(m_root).ReplaceLineEndings(string.Empty);
            m_lastCapture = Stopwatch.GetTimestamp();
        }
        return m_saved;
    }

    internal void CloseWindows()
    {
        m_retiring = true;
        foreach (HostWindow host in m_factory.HostWindows.OfType<HostWindow>().ToArray())
        {
            host.Close();
        }
        m_control.Layout = null;
    }

    private IRootDock CreateLayout(bool gameSelected)
    {
        var scene = new Document { Id = C_SCENE, Title = C_SCENE, CanClose = false, CanPin = false };
        var game = new Document { Id = C_GAME, Title = C_GAME, CanClose = false, CanPin = false };
        var tabs = new DocumentDock
        {
            Id = "Viewports",
            IsCollapsable = false,
            EnableWindowDrag = true,
            VisibleDockables = m_factory.CreateList<IDockable>(scene, game),
            ActiveDockable = gameSelected ? game : scene
        };
        IRootDock root = m_factory.CreateRootDock();
        root.Id = "EditorViewportDock";
        root.IsCollapsable = false;
        root.EnableGlobalDocking = true;
        root.VisibleDockables = m_factory.CreateList<IDockable>(tabs);
        root.DefaultDockable = tabs;
        root.ActiveDockable = tabs;
        return root;
    }

    private IDock MainTabs() => (IDock)m_root.DefaultDockable!;

    private void OnFloatingWindowClosing(
        object? sender,
        WindowClosingEventArgs args
    ) {
        if (
            m_retiring || sender is not HostWindow { Window.Layout: { } dock } host
            || !FindViewports(dock).Any()
        ) {
            return;
        }

        args.Cancel = true;
        // Move after the native closing callback so Dock can close the emptied host.
        Dispatcher.UIThread.Post(() =>
        {
            if (m_retiring || host.Window?.Layout is not { } layout)
            {
                return;
            }
            IDock target = MainTabs();
            foreach (Document viewport in FindViewports(layout).ToArray())
            {
                if (viewport.Owner is IDock owner)
                {
                    m_factory.MoveDockable(owner, target, viewport, target.ActiveDockable);
                }
            }
        });
    }

    private static Style CreateViewportContentStyle(IDataTemplate content)
    {
        // Tab visuals also consume Document data. Only the document body may realize a viewport.
        return new Style(selector => selector
            .OfType<DocumentControl>()
            .Template()
            .OfType<DeferredContentControl>()
            .Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(VIEWPORT_TEMPLATE_PROPERTY, content) }
        };
    }

    private static IEnumerable<Document> FindViewports(IDock dock)
    {
        foreach (IDockable item in dock.VisibleDockables ?? [])
        {
            if (item is Document document)
            {
                yield return document;
            }
            else if (item is IDock child)
            {
                foreach (Document nested in FindViewports(child))
                {
                    yield return nested;
                }
            }
        }
    }
}
