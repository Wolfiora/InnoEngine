using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Behaviors;
using Dock.Avalonia.Controls;
using Dock.Avalonia.Controls.Overlays;
using Dock.Controls.DeferredContentControl;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Dock.Serializer.SystemTextJson;
using Dock.Settings;
using Inno.Editor.Annotations;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaWorkbenchDock
{
    private const double FLOATING_FRAME_WIDTH_ALLOWANCE = 24;
    private const double FLOATING_FRAME_HEIGHT_ALLOWANCE = 48;

    private static readonly AttachedProperty<IDataTemplate?> BODY_TEMPLATE_PROPERTY = AvaloniaProperty
        .RegisterAttached<AvaloniaWorkbenchDock, DeferredContentControl, IDataTemplate?>("BodyTemplate");

    private static readonly AttachedProperty<EditorIcon> PANEL_ICON_PROPERTY = AvaloniaProperty
        .RegisterAttached<AvaloniaWorkbenchDock, ContentControl, EditorIcon>(
            "PanelIcon",
            EditorIcons.Resolve(IconIDs.INNO)
        );

    private static readonly FuncDataTemplate<EditorIcon> PANEL_ICON_TEMPLATE = new((
        icon,
        _
    ) => EditorIcons.Create(icon));

    private readonly WorkbenchFactory m_factory = new();
    private readonly DockSerializer m_serializer = new();
    private readonly Dictionary<string, ContentControl> m_panelSlots = [];
    private readonly Dictionary<string, AvaloniaDockRegion> m_panelRegions = [];
    private readonly Region[] m_regions;
    private string m_saved = string.Empty;
    private long m_lastCapture;
    private bool m_retiring;

    static AvaloniaWorkbenchDock()
    {
        BODY_TEMPLATE_PROPERTY.Changed.AddClassHandler<DeferredContentControl>((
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
        AvaloniaPlatformWindow window,
        AvaloniaEditorZoom zoom,
        DockControl center,
        DockControl left,
        DockControl right,
        DockControl bottom
    ) {
        m_regions =
        [
            CreateRegion(center, "Center"),
            CreateRegion(left, "Left"),
            CreateRegion(right, "Right"),
            CreateRegion(bottom, "Bottom")
        ];

        m_factory.DefaultHostWindowLocator = () =>
        {
            var host = new HostWindow { ShowInTaskbar = false, Focusable = true };
            host.Classes.Add("editor-workbench");
            host.ContentTemplate = new FuncDataTemplate<IRootDock>((
                layout,
                _
            ) =>
            {
                var overlay = new OverlayHost { Child = zoom.Wrap(new DockControl { Layout = layout }) };
                VisualTreeLifecycleBehavior.SetIsEnabled(overlay, true);
                return overlay;
            });
            zoom.Attach(host);
            AddPanelStyles(host);
            host.Closing += OnFloatingWindowClosing;
            window.TrackFloatingWindow(host);
            return host;
        };
        // Dock raises this after applying its layout and bounds, before showing the native host.
        m_factory.WindowOpened += (
            _,
            args
        ) =>
        {
            if (args.Window?.Host is HostWindow host)
            {
                FitFloatingPlacement(host, window.window);
            }
        };
    }

    internal bool isDragging => m_factory.DockControls.OfType<DockControl>().Any(static control => control.IsDraggingDock);

    internal void Show(
        string id,
        string title,
        Control content,
        AvaloniaDockRegion home,
        bool focus
    ) {
        GetSlot(id).Content = content;
        m_panelRegions[id] = home;
        Document? document = Find(id);
        if (document is null)
        {
            Region region = Home(id);
            document = new Document { Id = id, Title = title, CanClose = false, CanPin = false, CanFloat = true };
            IDock tabs = (IDock)region.root.DefaultDockable!;
            m_factory.AddDockable(tabs, document);
            if (tabs.ActiveDockable is null)
            {
                m_factory.SetActiveDockable(document);
            }
        }
        else if (m_regions.FirstOrDefault(region => region.root.HiddenDockables?.Contains(document) == true) is { } hiddenRegion)
        {
            if (document.OriginalOwner is not IDock previousDock || !ContainsDock(hiddenRegion.root, previousDock))
            {
                document.OriginalOwner = hiddenRegion.root.DefaultDockable;
            }
            m_factory.RestoreDockable(document);
        }
        if (focus && document.Owner is IDock owner)
        {
            m_factory.SetActiveDockable(document);
            m_factory.SetFocusedDockable(owner, document);
            (m_factory.FindRoot(document, static _ => true)?.Window?.Host as Window)?.Activate();
        }
    }

    internal void Hide(string id)
    {
        if (Find(id) is not { } document || document.Owner is not IDock owner || owner is IRootDock)
        {
            return;
        }
        GetSlot(id).Content = null;
        // Keep a dormant document in a main-window region when closing a floating panel.
        if (m_factory.FindRoot(document, static _ => true)?.Window is { } window)
        {
            IDock target = (IDock)FindWindowRegion(window, id).root.DefaultDockable!;
            m_factory.MoveDockable(owner, target, document, target.ActiveDockable);
        }
        m_factory.HideDockable(document);
    }

    internal IEnumerable<(string id, string title, bool active)> RailPanels(DockControl control)
    {
        Region region = GetRegion(control);
        return Documents(region.root)
            .Select(document => (document.Id, document.Title, (document.Owner as IDock)?.ActiveDockable == document))
            .Concat((region.root.HiddenDockables ?? []).OfType<Document>().Select(document => (document.Id, document.Title, false)));
    }

    internal bool HasOpenPanels(DockControl control) => Documents(GetRegion(control).root).Any();

    internal void ClearContent(string id)
    {
        if (m_panelSlots.TryGetValue(id, out ContentControl? slot))
        {
            slot.Content = null;
        }
    }

    internal IEnumerable<string> HiddenPanelIDs()
        => m_regions.SelectMany(static region => region.root.HiddenDockables ?? []).Select(static item => item.Id);

    internal void SetIcon(
        string id,
        EditorIcon icon
    ) => GetSlot(id).SetValue(PANEL_ICON_PROPERTY, icon);

    internal Control CreateIcon(string id)
    {
        var view = new ContentControl { ContentTemplate = PANEL_ICON_TEMPLATE };
        _ = view.Bind(ContentControl.ContentProperty, GetSlot(id).GetObservable((AvaloniaProperty)PANEL_ICON_PROPERTY));
        return view;
    }

    internal void Restore(string? saved)
    {
        if (string.IsNullOrEmpty(saved))
        {
            return;
        }
        string[] layouts = JsonSerializer.Deserialize<string[]>(saved)
                           ?? throw new FormatException("The Editor docking layout does not contain any regions.");
        if (layouts.Length != m_regions.Length)
        {
            throw new FormatException("The Editor docking layout has an invalid region count.");
        }
        IRootDock[] roots = layouts.Select(DeserializeRoot).ToArray();
        for (int index = 0; index < roots.Length; index++)
        {
            SetRoot(m_regions[index], roots[index]);
        }
    }

    internal void RestoreCenter(string saved) => SetRoot(m_regions[0], DeserializeRoot(saved));

    internal string Capture(bool force)
    {
        if (force || m_saved.Length == 0 || Stopwatch.GetElapsedTime(m_lastCapture) >= TimeSpan.FromMilliseconds(500))
        {
            foreach (Region region in m_regions)
            {
                foreach (IDockWindow window in region.root.Windows ?? [])
                {
                    window.Save();
                }
            }
            m_saved = JsonSerializer.Serialize(m_regions.Select(region => m_serializer.Serialize(region.root)));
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
        foreach (ContentControl slot in m_panelSlots.Values)
        {
            slot.Content = null;
        }
        foreach (Region region in m_regions)
        {
            region.control.Layout = null;
        }
        m_panelSlots.Clear();
    }

    private Region CreateRegion(
        DockControl control,
        string name
    ) {
        var tabs = new DocumentDock
        {
            Id = name + "Tabs",
            IsCollapsable = false,
            EnableWindowDrag = true,
            VisibleDockables = m_factory.CreateList<IDockable>()
        };
        IRootDock root = m_factory.CreateRootDock();
        root.Id = name;
        root.IsCollapsable = false;
        root.EnableGlobalDocking = true;
        root.VisibleDockables = m_factory.CreateList<IDockable>(tabs);
        root.DefaultDockable = tabs;
        root.ActiveDockable = tabs;
        var region = new Region(control, root);
        AddPanelStyles(control);
        control.Factory = m_factory;
        control.InitializeLayout = true;
        control.AttachedToVisualTree += (
            _,
            _
        ) =>
        {
            if (!m_retiring && control.Layout is null)
            {
                control.Layout = region.root;
            }
        };
        return region;
    }

    private void AddPanelStyles(StyledElement owner)
    {
        var content = new FuncDataTemplate<Document>((
            document,
            _
        ) => document is null ? null : GetSlot(document.Id));
        var icon = new FuncDataTemplate<Document>((
            document,
            _
        ) => document is null ? null : CreateIcon(document.Id));
        owner.Styles.Add(new Style(selector => selector
            .OfType<DocumentControl>()
            .Template()
            .OfType<DeferredContentControl>()
            .Name("PART_ContentPresenter"))
        {
            Setters = { new Setter(BODY_TEMPLATE_PROPERTY, content) }
        });
        owner.Styles.Add(new Style(selector => selector.OfType<DocumentControl>())
        {
            Setters = { new Setter(DocumentControl.IconTemplateProperty, icon) }
        });
    }

    private ContentControl GetSlot(string id)
    {
        if (!m_panelSlots.TryGetValue(id, out ContentControl? slot))
        {
            slot = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            m_panelSlots.Add(id, slot);
        }
        return slot;
    }

    private Region Home(string id) => m_regions[(int)m_panelRegions.GetValueOrDefault(id, AvaloniaDockRegion.Right)];

    private IRootDock DeserializeRoot(string saved)
        => m_serializer.Deserialize<IRootDock>(saved)
           ?? throw new FormatException("An Editor docking region does not have a root.");

    private Region GetRegion(DockControl control) => m_regions.First(item => item.control == control);

    private Document? Find(string id)
        => m_regions
            .SelectMany(region => Documents(region.root)
                .Concat(
                    (region.root.Windows ?? [])
                        .Where(window => window.Layout is not null)
                        .SelectMany(window => Documents(window.Layout!))
                )
                .Concat((region.root.HiddenDockables ?? []).OfType<Document>()))
            .FirstOrDefault(document => document.Id == id);

    private void OnFloatingWindowClosing(
        object? sender,
        WindowClosingEventArgs args
    ) {
        if (m_retiring || sender is not HostWindow { Window: { Layout: { } layout } window } || !Documents(layout).Any())
        {
            return;
        }
        args.Cancel = true;
        // Move after the native closing callback so Dock can close the emptied host.
        Dispatcher.UIThread.Post(() =>
        {
            if (m_retiring)
            {
                return;
            }
            foreach (Document panel in Documents(layout).ToArray())
            {
                if (panel.Owner is IDock owner)
                {
                    IDock target = (IDock)FindWindowRegion(window, panel.Id).root.DefaultDockable!;
                    m_factory.MoveDockable(owner, target, panel, target.ActiveDockable);
                }
            }
        });
    }

    private Region FindWindowRegion(
        IDockWindow window,
        string id
    ) => m_regions.FirstOrDefault(region => region.root.Windows?.Contains(window) == true) ?? Home(id);

    private static void FitFloatingPlacement(
        HostWindow host,
        Window owner
    ) {
        if (host.WindowState != WindowState.Normal || !double.IsFinite(host.Width) || !double.IsFinite(host.Height))
        {
            return;
        }

        PixelPoint position = host.Position;
        Screen? screen = host.Screens.ScreenFromPoint(position) ?? host.Screens.ScreenFromWindow(owner) ?? host.Screens.Primary;
        if (screen?.WorkingArea is not { Width: > 0, Height: > 0 } area)
        {
            return;
        }

        // The native frame is measured during Show. Budget room for it before the first visible frame.
        double scale = screen.Scaling;
        double maxWidth = Math.Floor(area.Width / scale - FLOATING_FRAME_WIDTH_ALLOWANCE);
        double width = Math.Max(host.MinWidth, Math.Min(host.Width, maxWidth));
        double maxHeight = Math.Floor(area.Height / scale - FLOATING_FRAME_HEIGHT_ALLOWANCE);
        double height = Math.Max(host.MinHeight, Math.Min(host.Height, maxHeight));
        var frameSize = new Size(width + FLOATING_FRAME_WIDTH_ALLOWANCE, height + FLOATING_FRAME_HEIGHT_ALLOWANCE);
        PixelSize frame = PixelSize.FromSize(frameSize, scale);
        int x = Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - frame.Width));
        int y = Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - frame.Height));

        if (width != host.Width || height != host.Height)
        {
            host.SetSize(width, height);
        }
        if (x != position.X || y != position.Y)
        {
            host.SetPosition(x, y);
        }
    }

    private static void SetRoot(
        Region region,
        IRootDock root
    ) {
        root.EnableGlobalDocking = true;
        region.root = root;
        if (region.control.Layout is not null)
        {
            region.control.Layout = root;
        }
    }

    private static bool ContainsDock(
        IDock root,
        IDock target
    ) => root == target || (root.VisibleDockables ?? []).OfType<IDock>().Any(dock => ContainsDock(dock, target));

    private static IEnumerable<Document> Documents(IDock dock)
        => (dock.VisibleDockables ?? []).SelectMany(static item => item switch
        {
            Document document => [document],
            IDock child => Documents(child),
            _ => []
        });

    private sealed class WorkbenchFactory : Factory, IDockDragSourcePreviewProvider
    {
        IDisposable? IDockDragSourcePreviewProvider.CreateDragSourcePreview(
            IDockable source,
            DockControl host
        ) {
            if (source is not Document { Owner: IDocumentDock { VisibleDockables.Count: 1 } pane })
            {
                return null;
            }

            // The pane body cannot accept its only tab. Disable this surface during
            // the drag so a Float preview uses Dock's normal floating drop path.
            DockPanel? surface = host.GetVisualDescendants().OfType<DockPanel>().FirstOrDefault(
                panel => (
                    panel.Name == "PART_DockPanel"
                    && panel.TemplatedParent is DocumentControl
                    && ReferenceEquals(panel.DataContext, pane)
                )
            );
            return surface?.SetValue(DockProperties.IsDropEnabledProperty, false, BindingPriority.Animation);
        }
    }

    private sealed class Region(
        DockControl control,
        IRootDock root
    ) {
        internal readonly DockControl control = control;
        internal IRootDock root = root;
    }
}
