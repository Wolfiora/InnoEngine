using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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
    private const string C_PLAY_ENTER = "play-mode/enter";
    private const string C_PLAY_PAUSE = "play-mode/pause";
    private const string C_PLAY_RESUME = "play-mode/resume";
    private const string C_PLAY_STEP = "play-mode/step";
    private const string C_PLAY_EXIT = "play-mode/exit";
    private const double C_TITLE_DRAG_THRESHOLD = 4;
    private static readonly Geometry MAXIMIZE_ICON = Geometry.Parse("M 3 3 H 13 V 13 H 3 Z");
    private static readonly Geometry RESTORE_ICON = Geometry.Parse("M 5 5 V 2 H 14 V 11 H 11 M 2 5 H 11 V 14 H 2 Z");

    /// <summary>
    /// Width or height of a workbench region separator when both adjacent regions are visible.
    /// </summary>
    public static readonly GridLength REGION_GUTTER = new(5);

    /// <summary>
    /// Width of the side rails and the aligned main menu slot.
    /// </summary>
    public static readonly GridLength RAIL_WIDTH = new(38);

    private readonly EditorInteractions m_interactions;
    private readonly Queue<Action> m_pending = new();
    private readonly AvaloniaProjectPicker m_projects;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly AvaloniaConsole m_console;
    private readonly AvaloniaFileBrowser m_fileBrowser;
    private readonly AvaloniaStatistics m_statistics = new();
    private readonly AvaloniaWorkbenchDock m_dock;
    private readonly Dictionary<string, Control> m_builtinPanelViews;
    private readonly AvaloniaHierarchy m_hierarchy;
    private readonly AvaloniaInspector m_inspector;
    private double m_hierarchyWeight = 256;
    private double m_inspectorWeight = 304;
    private double m_bottomFraction = 0.25;
    private PointerPressedEventArgs? m_titlePress;
    private Point m_titlePressPosition;
    private string m_playAction = C_PLAY_ENTER;
    private ulong m_selectionVersion;
    private bool m_refreshPending = true;
    private (Guid settings, long catalog, long assets)? m_typeIconRevision;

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
        WindowMinimize.IsEnabled = window.window.CanMinimize;
        UpdateWindowButtons();
        m_console = new AvaloniaConsole(() => m_pending.Enqueue(
            () => Execute(new EditorActionRequest(Inno.Editor.Diagnostics.EditorConsoleActionIDs.CLEAR))
        ));
        m_fileBrowser = new AvaloniaFileBrowser(interactions, m_pending.Enqueue, request => Execute(request));
        m_hierarchy = new AvaloniaHierarchy(
            interactions,
            m_pending.Enqueue,
            (
                request,
                selectResult
            ) => Execute(request, selectResult: selectResult),
            message => Status.Text = message
        );
        m_inspector = new AvaloniaInspector(
            interactions,
            m_pending.Enqueue,
            (
                request,
                confirmation
            ) => Execute(request, confirmation),
            () => m_refreshPending = true,
            () => Status.Text,
            message => Status.Text = message,
            m_fileBrowser.ResolveDraggedAsset
        );
        m_builtinPanelViews = new()
        {
            [HierarchyPanel.C_ID] = m_hierarchy,
            [InspectorPanel.C_ID] = m_inspector,
            [SceneViewPanel.C_ID] = scene,
            [GameViewPanel.C_ID] = game,
            [FileBrowserPanel.C_ID] = m_fileBrowser,
            [ConsolePanel.C_ID] = m_console,
            [StatisticsPanel.C_ID] = m_statistics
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
        Window window = m_presentation.window.window;
        NativeMenu.SetMenu(window, m_nativeMenu);
        window.PropertyChanged += OnWindowPropertyChanged;
        m_interactions.events.dispatched += OnEditorEvent;
    }

    internal void CloseFloatingWindows() => m_dock.CloseWindows();

    internal void Disconnect()
    {
        m_inspector.FinishInspectorEdit();
        m_inspector.ClearPropertyDrawers();
        m_interactions.events.dispatched -= OnEditorEvent;
        m_presentation.window.window.PropertyChanged -= OnWindowPropertyChanged;
        m_settingsWindow?.Close();
        m_settingsWindow = null;
        m_exportWindow?.Retire();
        m_exportWindow = null;
        m_exportForm = null;
        m_progressWindow?.Close();
        m_extensionDialog?.Close();
        CloseShaderGraph();
        MainMenuEntry.ItemsSource = null;
        m_nativeMenu.Items.Clear();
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
        UpdatePlayToolbar();
        m_inspector.AdvancePropertyDrawers(m_hierarchy.IsEnabled && m_selectionVersion == m_interactions.selection.version);
        if (m_hierarchy.IsEnabled && m_refreshPending)
        {
            m_refreshPending = false;
            RefreshHierarchy();
        }
        else if (m_hierarchy.IsEnabled && m_selectionVersion != m_interactions.selection.version)
        {
            SyncSelection();
        }
        AdvanceSettings();
        AdvanceExport();
        AdvanceProgress(modals);
        AdvancePanels(context, panels);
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
        if (m_interactions.TryGetModule(out EditorTypeIcons? icons) && icons is not null)
        {
            (Guid, long, long) revision = (icons.revision, icons.catalogVersion, icons.assetRevision);
            if (m_typeIconRevision != revision)
            {
                m_typeIconRevision = revision;
                m_hierarchy.RefreshIcons(icons);
                m_inspector.RefreshIcons(icons);
            }
            if (m_fileBrowser.IsEffectivelyVisible && TopLevel.GetTopLevel(m_fileBrowser) is not null
                && m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
            ) {
                m_fileBrowser.Advance(assets, icons);
            }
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
            && playMode.state != m_hierarchy.playState
        ) {
            m_hierarchy.playState = playMode.state;
            m_hierarchy.IsEnabled = m_hierarchy.playState is not (EditorPlayModeState.Preparing or EditorPlayModeState.Stopping);
            if (m_hierarchy.IsEnabled)
            {
                // Replace the old world's targets before dispatching any queued selections.
                m_refreshPending = false;
                RefreshHierarchy();
            }
        }
    }

    private void OnEditorEvent(Event evnt)
    {
        if (evnt is EditorActionCompletedEvent completed)
        {
            if (completed.action is not (AvaloniaHierarchy.C_SELECT or AvaloniaHierarchy.C_CLEAR_SELECTION))
            {
                m_refreshPending = true;
            }
            m_menuNeedsRefresh = true;
        }
    }

    private void RefreshHierarchy()
    {
        m_hierarchy.Refresh();
        SyncSelection();
    }

    private void SyncSelection()
    {
        m_selectionVersion = m_interactions.selection.version;
        m_menuNeedsRefresh = true;
        SceneObjectSnapshot[] selection = m_hierarchy.SyncSelection();
        if (!m_inspector.TryRefreshFontAsset() && !m_inspector.TryRefreshDataAsset(m_fileBrowser.ResolveDraggedAsset))
        {
            m_inspector.Refresh(selection);
        }
        UndoButton.IsEnabled = m_inspector.isEditing || m_interactions.Query(new EditorActionRequest(AvaloniaInspector.C_UNDO)).canExecute;
        RedoButton.IsEnabled = m_interactions.Query(new EditorActionRequest(AvaloniaInspector.C_REDO)).canExecute;
    }

    private void Execute(
        EditorActionRequest request,
        string? confirmation = null,
        bool selectResult = false
    ) {
        m_inspector.FinishInspectorEdit();
        EditorActionResult result = m_interactions.Execute(request);
        Status.Text = result.succeeded ? confirmation : result.message;
        if (result.succeeded && request.action == AssetActionIDs.OPEN && result.objects.Count == 1)
        {
            OpenShaderGraph(result.objects[0]);
        }
        if (selectResult && result.succeeded && result.objects.Count != 0)
        {
            _ = m_interactions.Execute(new EditorActionRequest(AvaloniaHierarchy.C_SELECT, [result.objects[0]]));
        }
    }

    private void OnTitleToolbarPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        Window window = m_presentation.window.window;
        if (
            sender is not Border title
            || !args.Pointer.IsPrimary
            || args.GetCurrentPoint(window).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
        ) {
            return;
        }
        args.Handled = true;
        if (args.ClickCount == 2)
        {
            ToggleWindowMaximize();
            return;
        }
        // Wait for movement before handing off to the native drag loop so it cannot consume a double-click.
        m_titlePress = args;
        m_titlePressPosition = args.GetPosition(window);
        args.Pointer.Capture(title);
    }

    private void OnTitleToolbarMoved(
        object? sender,
        PointerEventArgs args
    ) {
        if (m_titlePress is not { } press || args.Pointer != press.Pointer)
        {
            return;
        }
        Window window = m_presentation.window.window;
        Point delta = args.GetPosition(window) - m_titlePressPosition;
        if (Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) >= C_TITLE_DRAG_THRESHOLD)
        {
            m_titlePress = null;
            args.Pointer.Capture(null);
            args.Handled = true;
            window.BeginMoveDrag(press);
        }
    }

    private void OnTitleToolbarReleased(
        object? sender,
        PointerReleasedEventArgs args
    ) {
        if (m_titlePress?.Pointer == args.Pointer && args.InitialPressMouseButton == MouseButton.Left)
        {
            m_titlePress = null;
            args.Pointer.Capture(null);
            args.Handled = true;
        }
    }

    private void OnTitleToolbarCaptureLost(
        object? sender,
        PointerCaptureLostEventArgs args
    ) {
        if (m_titlePress?.Pointer == args.Pointer)
        {
            m_titlePress = null;
        }
    }

    private void OnWindowPropertyChanged(
        object? sender,
        AvaloniaPropertyChangedEventArgs args
    ) {
        if (args.Property == Window.WindowStateProperty || args.Property == Window.CanMaximizeProperty)
        {
            UpdateWindowButtons();
        }
    }

    private void UpdateWindowButtons()
    {
        Window window = m_presentation.window.window;
        bool restore = window.WindowState is WindowState.Maximized or WindowState.FullScreen;
        string label = restore ? "Restore" : "Maximize";
        WindowMaximize.IsEnabled = window.CanMaximize || restore;
        WindowMaximizeIcon.Data = restore ? RESTORE_ICON : MAXIMIZE_ICON;
        ToolTip.SetTip(WindowMaximize, label);
        AutomationProperties.SetName(WindowMaximize, label);
    }

    private void OnWindowMinimize(
        object? sender,
        RoutedEventArgs args
    ) => m_presentation.window.window.WindowState = WindowState.Minimized;

    private void OnWindowMaximize(
        object? sender,
        RoutedEventArgs args
    ) => ToggleWindowMaximize();

    private void ToggleWindowMaximize()
    {
        Window window = m_presentation.window.window;
        if (window.WindowState is WindowState.Maximized or WindowState.FullScreen)
        {
            window.WindowState = WindowState.Normal;
        }
        else if (window.CanMaximize)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    private void OnWindowClose(
        object? sender,
        RoutedEventArgs args
    ) => m_presentation.window.window.Close();

    private void OnOpenProject(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaOpenProjectAction.C_ID)));

    private void OnSave(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(SceneActionIDs.SAVE), "Saved"));

    private void OnUndo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaInspector.C_UNDO)));

    private void OnRedo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaInspector.C_REDO)));

    private void OnPlay(
        object? sender,
        RoutedEventArgs args
    ) {
        var request = new EditorActionRequest(m_playAction);
        m_pending.Enqueue(() => Execute(request));
    }

    private void OnStep(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(C_PLAY_STEP)));

    private void OnStop(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(C_PLAY_EXIT)));

    private void UpdatePlayToolbar()
    {
        _ = m_interactions.TryGetModule(out IEditorPlayMode? playMode);
        (string action, string label, string icon) = playMode switch
        {
            { isPaused: true } => (C_PLAY_RESUME, "Resume", EditorIcons.PLAY),
            { isPlaying: true } => (C_PLAY_PAUSE, "Pause", EditorIcons.PAUSE),
            _ => (C_PLAY_ENTER, "Play", EditorIcons.PLAY)
        };
        if (m_playAction != action)
        {
            m_playAction = action;
            PlayIcon.Text = icon;
            ToolTip.SetTip(PlayButton, label);
            AutomationProperties.SetName(PlayButton, label);
        }
        PlayButton.IsEnabled = m_interactions.Query(new EditorActionRequest(action)).canExecute;
        StepButton.IsEnabled = m_interactions.Query(new EditorActionRequest(C_PLAY_STEP)).canExecute;
        StopButton.IsEnabled = m_interactions.Query(new EditorActionRequest(C_PLAY_EXIT)).canExecute;
    }
}
