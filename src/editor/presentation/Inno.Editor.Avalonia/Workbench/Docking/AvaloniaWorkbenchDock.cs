using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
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
    private readonly EditorIcons m_icons = new();

    private readonly FuncDataTemplate<EditorIcon> m_panelIconTemplate;
    private readonly WorkbenchFactory m_factory = new();
    private readonly DockSerializer m_serializer = new();
    private readonly Dictionary<string, ContentControl> m_panelSlots = [];
    private readonly Dictionary<string, AvaloniaDockRegion> m_panelRegions = [];
    private readonly Region[] m_regions;
    private readonly Action<string> m_closePanel;
    private readonly Window m_mainWindow;
    private string m_saved = string.Empty;
    private long m_lastCapture;
    private bool m_retiring;
    private Document? m_dragSource;
    private Region? m_previewRail;
    private Border? m_railMarker;

    internal AvaloniaWorkbenchDock(
        AvaloniaPlatformWindow window,
        AvaloniaEditorZoom zoom,
        DockControl center,
        DockControl left,
        DockControl right,
        DockControl bottom,
        Action<string> closePanel
    ) {
        m_panelIconTemplate = new FuncDataTemplate<EditorIcon>((
            icon,
            _
        ) => m_icons.Create(icon));
        m_closePanel = closePanel;
        m_mainWindow = window.window;
        m_regions =
        [
            CreateRegion(center, "Center"),
            CreateRegion(left, "Left"),
            CreateRegion(right, "Right"),
            CreateRegion(bottom, "Bottom")
        ];

        m_factory.DockableClosing += (
            _,
            args
        ) =>
        {
            if (args.Dockable is Document document)
            {
                args.Cancel = true;
                m_closePanel(document.Id);
            }
        };
        m_factory.DockableDocked += (
            _,
            _
        ) => Dispatcher.UIThread.Post(NormalizeRegions);
        AttachRailInput(m_mainWindow);
        m_factory.DefaultHostWindowLocator = () =>
        {
            var host = new HostWindow
            {
                ShowInTaskbar = false,
                Focusable = true,
                WindowDecorations = WindowDecorations.BorderOnly
            };
            host.Classes.Add("editor-workbench");
            host.ContentTemplate = new FuncDataTemplate<IRootDock>((
                layout,
                _
            ) =>
            {
                var overlay = new OverlayHost { Content = zoom.Wrap(new DockControl { Layout = layout }) };
                VisualTreeLifecycleBehavior.SetIsEnabled(overlay, true);
                return overlay;
            });
            zoom.Attach(host);
            AttachRailInput(host);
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

    internal void RegisterRail(
        DockControl control,
        AvaloniaDockRail rail
    ) {
        Region region = GetRegion(control);
        region.rail = rail;
        rail.DataContext = RegionPane(region);
        DockProperties.SetIsDropArea(rail, true);
        control.RegisterExternalDockSurface(rail);
    }

    internal void RestoreRailMarker(AvaloniaDockRail rail)
    {
        if (m_previewRail?.rail == rail && m_railMarker is { } marker && !rail.Children.Contains(marker))
        {
            rail.Children.Add(marker);
        }
    }

    internal void RefreshRailPreview()
    {
        if (!isDragging)
        {
            ClearRailPreview();
        }
    }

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
            document = new Document { Id = id, Title = title, CanClose = true, CanPin = false, CanFloat = true };
            IDock tabs = RegionPane(region);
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
                document.OriginalOwner = RegionPane(hiddenRegion);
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
            IDock target = RegionPane(FindWindowRegion(window, id));
            m_factory.MoveDockable(owner, target, document, target.ActiveDockable);
        }
        m_factory.HideDockable(document);
        NormalizeRegions();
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
    ) => GetSlot(id).SetValue(HeaderedContentControl.HeaderProperty, icon);

    internal Control CreateIcon(string id)
    {
        var view = new ContentControl { ContentTemplate = m_panelIconTemplate };
        _ = view.Bind(ContentControl.ContentProperty, GetSlot(id).GetObservable((AvaloniaProperty)HeaderedContentControl.HeaderProperty));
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
        NormalizeRegions();
    }

    internal void RestoreCenter(string saved)
    {
        SetRoot(m_regions[0], DeserializeRoot(saved));
        NormalizeRegions();
    }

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
        ClearRailPreview();
        m_mainWindow.RemoveHandler(InputElement.PointerPressedEvent, OnRailPointerPressed);
        m_mainWindow.RemoveHandler(InputElement.PointerMovedEvent, OnRailPointerMoved);
        m_mainWindow.RemoveHandler(InputElement.PointerReleasedEvent, OnRailPointerReleased);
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
            if (region.rail is { } rail)
            {
                region.control.UnregisterExternalDockSurface(rail);
            }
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

    private void NormalizeRegions()
    {
        if (m_retiring)
        {
            return;
        }
        foreach (Region region in m_regions)
        {
            IDocumentDock[] panes = DocumentDocks(region.root).ToArray();
            IDocumentDock? keep = panes.FirstOrDefault(static pane => pane.VisibleDockables is { Count: > 0 })
                                  ?? panes.FirstOrDefault();
            if (keep is null)
            {
                continue;
            }
            if (region.rail is { } rail)
            {
                rail.DataContext = keep;
            }
            foreach (IDocumentDock pane in panes)
            {
                pane.LayoutMode = DocumentLayoutMode.Tabbed;
                pane.IsCollapsable = pane != keep;
                if (pane != keep && pane.VisibleDockables is { Count: 0 })
                {
                    m_factory.CollapseDock(pane);
                }
            }
            if (region.root.VisibleDockables?.Contains(region.root.DefaultDockable!) != true)
            {
                region.root.DefaultDockable = region.root.VisibleDockables?.FirstOrDefault();
            }
            IEnumerable<Document> floating = (region.root.Windows ?? [])
                .OfType<IDockWindow>()
                .Select(window => window.Layout)
                .OfType<IRootDock>()
                .SelectMany(Documents);
            IEnumerable<Document> documents = Documents(region.root)
                .Concat((region.root.HiddenDockables ?? []).OfType<Document>())
                .Concat(floating);
            foreach (Document document in documents)
            {
                document.CanClose = true;
            }
        }
    }

    private void AttachRailInput(Window window)
    {
        window.AddHandler(InputElement.PointerPressedEvent, OnRailPointerPressed, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerMovedEvent, OnRailPointerMoved, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerReleasedEvent, OnRailPointerReleased, RoutingStrategies.Tunnel);
    }

    private void OnRailPointerPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        if (sender is Window window && args.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
        {
            m_dragSource = args.Source is Visual visual
                           ? (visual as DocumentTabStripItem ?? visual.FindAncestorOfType<DocumentTabStripItem>())?.DataContext as Document
                           : null;
        }
    }

    private Region? FindRail(PointerEventArgs args)
    {
        if (!isDragging || args.Source is not Visual source || !source.IsAttachedToVisualTree())
        {
            return null;
        }
        PixelPoint position = source.PointToScreen(args.GetPosition(source));
        return m_regions.FirstOrDefault(region => (
            region.rail is { IsEffectivelyVisible: true } rail
            && rail.IsAttachedToVisualTree()
            && new Rect(rail.Bounds.Size).Contains(rail.PointToClient(position))
        ));
    }

    private void OnRailPointerMoved(
        object? sender,
        PointerEventArgs args
    ) {
        Region? region = m_dragSource is null ? null : FindRail(args);
        if (region == m_previewRail)
        {
            return;
        }
        ClearRailPreview();
        if (region?.rail is { } rail && m_dragSource is { } source)
        {
            var marker = new Border { Height = 28, Child = CreateIcon(source.Id), IsHitTestVisible = false };
            marker[!Border.BackgroundProperty] = new DynamicResourceExtension("DockTargetIndicatorBrush");
            rail.Children.Add(marker);
            m_previewRail = region;
            m_railMarker = marker;
        }
    }

    private void OnRailPointerReleased(
        object? sender,
        PointerReleasedEventArgs args
    ) {
        if (args.InitialPressMouseButton == MouseButton.Left && m_dragSource is { } source && FindRail(args) is { } region)
        {
            // Give Dock the release first so it can unwind its pointer capture and projection.
            Dispatcher.UIThread.Post(() =>
            {
                if (m_retiring || source.Owner is not IDock owner || owner is IRootDock)
                {
                    return;
                }
                if (!ContainsDock(region.root, owner))
                {
                    IDock target = RegionPane(region);
                    m_factory.MoveDockable(owner, target, source, target.ActiveDockable);
                }
                m_closePanel(source.Id);
            });
        }
        m_dragSource = null;
        ClearRailPreview();
    }

    private void ClearRailPreview()
    {
        if (m_railMarker is { } marker)
        {
            m_previewRail?.rail?.Children.Remove(marker);
        }
        m_railMarker = null;
        m_previewRail = null;
    }

    private void AddPanelStyles(Control owner)
    {
        // Dock binds its deferred presenter's ContentTemplate locally. Register the
        // document body in the owning dock's template lookup, including floating hosts.
        var content = new FuncDataTemplate<Document>((
            document,
            _
        ) => document is null || m_retiring ? null : new PanelBody(GetSlot(document.Id)));
        owner.DataTemplates.Add(content);
        var icon = new FuncDataTemplate<Document>((
            document,
            _
        ) => document is null ? null : CreateIcon(document.Id));
        owner.Styles.Add(new Style(selector => selector.OfType<DocumentControl>())
        {
            Setters = { new Setter(DocumentControl.IconTemplateProperty, icon) }
        });
    }

    private ContentControl GetSlot(string id)
    {
        if (!m_panelSlots.TryGetValue(id, out ContentControl? slot))
        {
            slot = new PanelSlot
            {
                Header = m_icons.Resolve(IconIDs.INNO),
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
                    IDock target = RegionPane(FindWindowRegion(window, panel.Id));
                    m_factory.MoveDockable(owner, target, panel, target.ActiveDockable);
                }
            }
        });
    }

    private Region FindWindowRegion(
        IDockWindow window,
        string id
    ) => m_regions.FirstOrDefault(region => region.root.Windows?.Contains(window) == true) ?? Home(id);

    private void SetRoot(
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

    private void FitFloatingPlacement(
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

    private bool ContainsDock(
        IDock root,
        IDock target
    ) => root == target || (root.VisibleDockables ?? []).OfType<IDock>().Any(dock => ContainsDock(dock, target));

    private IEnumerable<IDocumentDock> DocumentDocks(IDock dock)
        => dock is IDocumentDock documents
           ? [documents]
           : (dock.VisibleDockables ?? []).OfType<IDock>().SelectMany(DocumentDocks);

    private IDocumentDock RegionPane(Region region)
    {
        IDocumentDock[] panes = DocumentDocks(region.root).ToArray();
        return panes.FirstOrDefault(static pane => pane.VisibleDockables is { Count: > 0 }) ?? panes.First();
    }

    private IEnumerable<Document> Documents(IDock dock)
        => (dock.VisibleDockables ?? []).SelectMany(item => item switch
        {
            Document document => [document],
            IDock child => Documents(child),
            _ => []
        });

    // Dock also resolves the document template for tab chrome during teardown. Give each
    // presenter its own visual and transfer the live panel only between document bodies.
    private sealed class PanelBody(ContentControl slot) : Decorator
    {
        /// <inheritdoc/>
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
        {
            base.OnAttachedToVisualTree(args);
            if (this.GetVisualParent() is not DeferredContentPresenter)
            {
                return;
            }
            if (slot.Parent is PanelBody previous)
            {
                previous.Child = null;
            }
            Child = slot;
        }

        /// <inheritdoc/>
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
        {
            Child = null;
            base.OnDetachedFromVisualTree(args);
        }
    }

    private sealed class PanelSlot : HeaderedContentControl
    {
        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(ContentControl);
    }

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
        internal AvaloniaDockRail? rail;
    }
}
