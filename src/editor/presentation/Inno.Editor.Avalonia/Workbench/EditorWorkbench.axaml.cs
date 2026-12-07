using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Inno.Core.Events;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench : UserControl
{
    private const string C_SELECT = "editor/select";
    private const string C_CLEAR_SELECTION = "editor/clear-selection";
    private const string C_UNDO = "editor/undo";
    private const string C_REDO = "editor/redo";

    /// <summary>
    /// Width or height of a workbench region separator when both adjacent regions are visible.
    /// </summary>
    public static readonly GridLength REGION_GUTTER = new(5);

    private readonly EditorInteractions m_interactions;
    private readonly Dictionary<EditorObjectReference, TreeViewItem> m_items = [];
    private readonly Queue<Action> m_pending = new();
    private readonly AvaloniaProjectPicker m_projects;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly AvaloniaConsole m_console;
    private readonly AvaloniaFileBrowser m_fileBrowser;
    private readonly AvaloniaStatistics m_statistics = new();
    private readonly AvaloniaWorkbenchDock m_dock;
    private readonly Dictionary<string, Control> m_standardPanels;
    private readonly TreeView m_hierarchy = new() { Margin = new Thickness(4, 0, 4, 4) };
    private readonly StackPanel m_inspectorProperties = new();
    private double m_hierarchyWeight = 256;
    private double m_inspectorWeight = 304;
    private double m_bottomFraction = 0.25;
    private SceneObjectSnapshot? m_selected;
    private EditorPlayModeState m_hierarchyPlayState;
    private ulong m_selectionVersion;
    private bool m_refreshPending = true;
    private bool m_syncingSelection;

    internal EditorWorkbench(
        EditorInteractions interactions,
        AvaloniaViewport scene,
        AvaloniaViewport game,
        AvaloniaPresentationContext presentation,
        AvaloniaProjectPicker projects
    ) {
        m_interactions = interactions;
        m_presentation = presentation;
        m_projects = projects;
        AvaloniaPlatformWindow window = presentation.window;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        InitializeComponent();
        if (window.window.ExtendClientAreaToDecorationsHint)
        {
            Classes.Add("mac-title-bar");
            MainMenu.IsVisible = false;
            m_nativeMenu = new NativeMenu();
            NativeMenu.SetMenu(window.window, m_nativeMenu);
        }
        m_console = new AvaloniaConsole(() => m_pending.Enqueue(
            () => Execute(new EditorActionRequest(Inno.Editor.Diagnostics.EditorConsoleActionIDs.C_CLEAR))
        ));
        m_fileBrowser = new AvaloniaFileBrowser(interactions, m_pending.Enqueue, request => Execute(request));
        m_hierarchy.SelectionChanged += OnHierarchySelectionChanged;
        m_standardPanels = new()
        {
            [AvaloniaStandardPanel.C_HIERARCHY] = m_hierarchy,
            [AvaloniaStandardPanel.C_INSPECTOR] = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = m_inspectorProperties
            },
            [AvaloniaStandardPanel.C_SCENE] = scene,
            [AvaloniaStandardPanel.C_GAME] = game,
            [AvaloniaStandardPanel.C_ASSETS] = m_fileBrowser,
            [AvaloniaStandardPanel.C_CONSOLE] = m_console,
            [AvaloniaStandardPanel.C_STATS] = m_statistics
        };
        m_dock = new AvaloniaWorkbenchDock(window, ViewportDock, LeftDock, RightDock, BottomDock);
    }

    internal AvaloniaWorkbenchLayout CaptureLayout(
        int width,
        int height,
        WindowState windowState,
        bool force
    ) {
        double upperWeight = Workspace.RowDefinitions[0].Height.Value;
        double bottomWeight = Workspace.RowDefinitions[2].Height.Value;
        if (BottomPane.IsVisible)
        {
            m_bottomFraction = bottomWeight / (upperWeight + bottomWeight);
        }
        return new AvaloniaWorkbenchLayout(
            width,
            height,
            LeftPane.IsVisible ? Workspace.ColumnDefinitions[1].Width.Value : m_hierarchyWeight,
            Workspace.ColumnDefinitions[3].Width.Value,
            RightPane.IsVisible ? Workspace.ColumnDefinitions[5].Width.Value : m_inspectorWeight,
            m_bottomFraction,
            Application.Current!.RequestedThemeVariant == ThemeVariant.Light,
            m_dock.Capture(force),
            windowState
        );
    }

    internal void RestoreLayout(AvaloniaWorkbenchLayout layout)
    {
        Application.Current!.RequestedThemeVariant = layout.lightTheme ? ThemeVariant.Light : ThemeVariant.Dark;
        m_hierarchyWeight = layout.hierarchy;
        m_inspectorWeight = layout.inspector;
        m_bottomFraction = layout.bottomFraction;
        Workspace.ColumnDefinitions[1].Width = new GridLength(layout.hierarchy, GridUnitType.Star);
        Workspace.ColumnDefinitions[3].Width = new GridLength(layout.viewport, GridUnitType.Star);
        Workspace.ColumnDefinitions[5].Width = new GridLength(layout.inspector, GridUnitType.Star);
        Workspace.RowDefinitions[0].Height = new GridLength(1 - layout.bottomFraction, GridUnitType.Star);
        Workspace.RowDefinitions[2].Height = new GridLength(layout.bottomFraction, GridUnitType.Star);
        m_dock.Restore(layout.dockLayout);
        if (layout.previousCenterLayout is { Length: > 0 } center)
        {
            m_dock.RestoreCenter(center);
        }
        foreach (string id in layout.previousClosedPanels ?? [])
        {
            _ = m_interactions.For("editor/global").Execute("editor/close-panel", id);
        }
        if (layout.previousBottomPanel is { } bottom)
        {
            _ = m_interactions.For("editor/global").Execute("editor/open-panel", bottom);
        }
    }

    internal void Connect()
    {
        foreach (string id in m_dock.HiddenPanelIDs())
        {
            _ = m_interactions.For("editor/global").Execute("editor/close-panel", id);
        }
        m_interactions.events.dispatched += OnEditorEvent;
    }

    internal void CloseFloatingWindows() => m_dock.CloseWindows();

    internal void Disconnect()
    {
        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_interactions.events.dispatched -= OnEditorEvent;
        m_settingsWindow?.Close();
        m_settingsWindow = null;
        m_exportWindow?.Retire();
        m_exportWindow = null;
        m_exportForm = null;
        m_progressWindow?.Close();
        m_extensionDialog?.Close();
        CloseShaderGraph();
        MainMenu.ItemsSource = null;
        m_nativeMenu?.Items.Clear();
        ClearPanels();
        m_projects.Retire();
        m_pending.Clear();
    }

    internal void Advance(
        EditorContext context,
        IReadOnlyList<EditorPanelExtension> panels,
        IReadOnlyList<EditorModalExtension> modals
    ) {
        string projectDirectory = Path.TrimEndingDirectorySeparator(context.projectDirectory);
        string projectName = Path.GetFileName(projectDirectory);
        if (ProjectName.Text != projectName)
        {
            ProjectName.Text = projectName;
            ProjectInitial.Text = StringInfo.GetNextTextElement(projectName).ToUpperInvariant();
        }
        OpenProjectButton.IsEnabled = m_projects.canPick;
        PlayButton.IsEnabled = m_interactions.Query(new EditorActionRequest("play-mode/enter")).canExecute;
        StopButton.IsEnabled = m_interactions.Query(new EditorActionRequest("play-mode/exit")).canExecute;
        UpdateHierarchyPlayState();
        while (m_pending.TryDequeue(out Action? action))
        {
            action();
        }
        if (m_projects.Advance(context.projectDirectory) is { } projectError)
        {
            Status.Text = projectError;
        }
        UpdateHierarchyPlayState();
        AdvancePropertyDrawers();
        if (m_hierarchy.IsEnabled && m_refreshPending)
        {
            m_refreshPending = false;
            Refresh();
        }
        else if (m_hierarchy.IsEnabled && m_selectionVersion != m_interactions.selection.version)
        {
            SyncSelection();
        }
        AdvanceSettings();
        AdvanceExport();
        AdvanceProgress(modals);
        AdvancePanels(context, panels);
        AdvanceShaderGraphs();
        AdvanceMenu();
        if (m_progressWindow is null)
        {
            AdvanceExtensionDialog(context, modals);
        }
        if (m_console.IsEffectivelyVisible && TopLevel.GetTopLevel(m_console) is not null
            && m_interactions.TryGetModule(out AvaloniaConsoleSource? source) && source is not null
        ) {
            m_console.Advance(source, context.frame.totalTime);
        }
        if (m_fileBrowser.IsEffectivelyVisible && TopLevel.GetTopLevel(m_fileBrowser) is not null
            && m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
        ) {
            m_fileBrowser.Advance(assets);
        }
        if (m_statistics.IsEffectivelyVisible && TopLevel.GetTopLevel(m_statistics) is not null)
        {
            m_statistics.Advance(context);
        }
    }

    private void UpdateSidePane(
        Border panel,
        int pane,
        int splitter,
        int minimum,
        bool visible,
        ref double savedWeight
    ) {
        if (panel.IsVisible == visible && Workspace.ColumnDefinitions[pane].MinWidth != 0)
        {
            return;
        }
        panel.IsVisible = visible;
        ColumnDefinition column = Workspace.ColumnDefinitions[pane];
        if (!visible && column.Width.IsStar && column.Width.Value > 0)
        {
            savedWeight = column.Width.Value;
        }
        column.MinWidth = visible ? minimum : 0;
        column.Width = visible ? new GridLength(savedWeight, GridUnitType.Star) : new GridLength(0);
        Workspace.ColumnDefinitions[splitter].Width = visible ? REGION_GUTTER : new GridLength(0);
    }

    private void UpdateHierarchyPlayState()
    {
        if (m_interactions.TryGetModule(out IEditorPlayMode? playMode) && playMode is not null
            && playMode.state != m_hierarchyPlayState
        ) {
            m_hierarchyPlayState = playMode.state;
            m_hierarchy.IsEnabled = m_hierarchyPlayState is not (EditorPlayModeState.Preparing or EditorPlayModeState.Stopping);
            if (m_hierarchy.IsEnabled)
            {
                // Replace the old world's targets before dispatching any queued selections.
                m_refreshPending = false;
                Refresh();
            }
        }
    }

    private void OnEditorEvent(Event evnt)
    {
        if (evnt is EditorActionCompletedEvent)
        {
            m_refreshPending = true;
            m_menuNeedsRefresh = true;
        }
    }

    private void Refresh()
    {
        m_syncingSelection = true;
        try
        {
            var collapsed = new HashSet<EditorObjectReference>();
            foreach ((EditorObjectReference reference, TreeViewItem item) in m_items)
            {
                if (!item.IsExpanded)
                {
                    collapsed.Add(reference);
                }
            }
            m_items.Clear();
            m_hierarchy.Items.Clear();
            foreach (SceneObjectSnapshot scene in Capture<SceneObjectSnapshot>("scene/scenes"))
            {
                TreeViewItem sceneItem = AddItem(scene);
                m_hierarchy.Items.Add(sceneItem);
                foreach (SceneObjectSnapshot obj in Capture<SceneObjectSnapshot>("scene/objects", [scene.reference]))
                {
                    _ = AddItem(obj);
                }
            }
            foreach (TreeViewItem item in m_items.Values)
            {
                SceneObjectSnapshot snapshot = (SceneObjectSnapshot)item.Tag!;
                item.IsExpanded = !collapsed.Contains(snapshot.reference);
                if (snapshot.kind == SceneObjectKind.Scene)
                {
                    continue;
                }
                TreeViewItem parent = snapshot.parent is { } reference && m_items.TryGetValue(reference, out TreeViewItem? found)
                                      ? found
                                      : m_items[snapshot.scene];
                parent.Items.Add(item);
            }
            SyncSelection();
        }
        finally
        {
            m_syncingSelection = false;
        }
    }

    private TreeViewItem AddItem(SceneObjectSnapshot snapshot)
    {
        string icon = snapshot.kind == SceneObjectKind.Scene ? EditorIcons.C_SCENE : EditorIcons.C_OBJECT;
        var item = new TreeViewItem() { Header = EditorIcons.Label(icon, snapshot.name), Tag = snapshot, IsExpanded = true };
        AutomationProperties.SetName(item, snapshot.name);
        m_items.Add(snapshot.reference, item);
        return item;
    }

    private List<T> Capture<T>(
        string query,
        EditorObjectReference[]? targets = null,
        string? argumentJson = null
    ) {
        const int C_PAGE_SIZE = 250;
        List<T> snapshots = [];
        while (true)
        {
            EditorQueryResult result = m_interactions.CaptureQuery(
                new EditorQueryRequest(query, targets, argumentJson, offset: snapshots.Count, count: C_PAGE_SIZE)
            );
            if (result.value is not IReadOnlyList<T> page)
            {
                Status.Text = result.message;
                return snapshots;
            }
            snapshots.AddRange(page);
            if (page.Count < C_PAGE_SIZE)
            {
                return snapshots;
            }
        }
    }

    private void SyncSelection()
    {
        m_selectionVersion = m_interactions.selection.version;
        m_menuNeedsRefresh = true;
        EditorObjectReference? selection = m_interactions.GetSelection().primaryReference;
        bool previousSync = m_syncingSelection;
        m_syncingSelection = true;
        try
        {
            m_hierarchy.SelectedItem = selection is { } reference ? m_items.GetValueOrDefault(reference) : null;
        }
        finally
        {
            m_syncingSelection = previousSync;
        }
        SceneObjectSnapshot? snapshot = ((TreeViewItem?)m_hierarchy.SelectedItem)?.Tag as SceneObjectSnapshot;
        m_selected = snapshot;
        RefreshInspector(snapshot);
        NewObjectButton.IsEnabled = snapshot is not null
                                    && m_interactions.Query(
                                        new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [snapshot.scene])
                                    ).canExecute;
        UndoButton.IsEnabled = m_inspectorGesture?.isActive == true || m_interactions.Query(new EditorActionRequest(C_UNDO)).canExecute;
        RedoButton.IsEnabled = m_interactions.Query(new EditorActionRequest(C_REDO)).canExecute;
    }

    private void Execute(
        EditorActionRequest request,
        string? confirmation = null,
        bool selectResult = false
    ) {
        FinishInspectorEdit();
        EditorActionResult result = m_interactions.Execute(request);
        Status.Text = result.succeeded ? confirmation : result.message;
        if (result.succeeded && request.action == AssetActionIDs.C_OPEN && result.objects.Count == 1)
        {
            OpenShaderGraph(result.objects[0]);
        }
        if (selectResult && result.succeeded && result.objects.Count != 0)
        {
            _ = m_interactions.Execute(new EditorActionRequest(C_SELECT, [result.objects[0]]));
        }
    }

    private void OnTitleToolbarPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        Window window = m_presentation.window.window;
        if (!window.ExtendClientAreaToDecorationsHint && args.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
        {
            args.Handled = true;
            window.BeginMoveDrag(args);
        }
    }

    private void OnNewScene(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE), selectResult: true));

    private void OnOpenProject(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaOpenProjectAction.C_ID)));

    private void OnCreateObject(
        object? sender,
        RoutedEventArgs args
    ) {
        if (m_selected is { } selected)
        {
            m_pending.Enqueue(
                () => Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [selected.scene]), selectResult: true)
            );
        }
    }

    private void OnSave(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(SceneActionIDs.C_SAVE), "Saved"));

    private void OnUndo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(C_UNDO)));

    private void OnRedo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(C_REDO)));

    private void OnPlay(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest("play-mode/enter")));

    private void OnStop(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest("play-mode/exit")));

    private void OnHierarchySelectionChanged(
        object? sender,
        SelectionChangedEventArgs args
    ) {
        if (m_syncingSelection)
        {
            return;
        }
        if (m_hierarchy.SelectedItem is TreeViewItem { Tag: SceneObjectSnapshot selected })
        {
            m_pending.Enqueue(() =>
            {
                if (m_hierarchy.IsEnabled && m_items.ContainsKey(selected.reference))
                {
                    Execute(new EditorActionRequest(C_SELECT, [selected.reference]));
                }
            });
        }
        else
        {
            EditorPlayModeState playState = m_hierarchyPlayState;
            m_pending.Enqueue(() =>
            {
                if (m_hierarchy.IsEnabled && m_hierarchyPlayState == playState)
                {
                    Execute(new EditorActionRequest(C_CLEAR_SELECTION));
                }
            });
        }
    }
}
