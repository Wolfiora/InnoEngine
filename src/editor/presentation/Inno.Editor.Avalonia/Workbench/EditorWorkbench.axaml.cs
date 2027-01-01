using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Inno.Core.Events;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench : UserControl
{
    private const double TITLE_DRAG_THRESHOLD = 4;

    /// <summary>
    /// Width or height of a workbench region separator when both adjacent regions are visible.
    /// </summary>
    public static readonly GridLength REGION_GUTTER = new(5);

    /// <summary>
    /// Width of the side rails and the aligned main menu slot.
    /// </summary>
    public static readonly GridLength RAIL_WIDTH = new(38);

    private readonly EditorInteractionRuntime m_runtime;
    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaContentControls m_contentControls;
    private readonly Queue<Action> m_pending = new();
    private readonly AvaloniaProjectPicker m_projects;
    private readonly AvaloniaPresentationContext m_presentation;
    private readonly AvaloniaConsole m_console;
    private readonly AvaloniaFileBrowser m_fileBrowser;
    private readonly AvaloniaStatistics m_statistics = new();
    private readonly AvaloniaWorkbenchDock m_dock;
    private readonly AvaloniaHierarchy m_hierarchy;
    private readonly AvaloniaInspector m_inspector;
    private readonly AvaloniaEditorModules m_editorModules;
    private IDisposable? m_themeSubscription;
    private double m_hierarchyWeight = 256;
    private double m_inspectorWeight = 304;
    private double m_bottomFraction = 0.25;
    private PointerPressedEventArgs? m_titlePress;
    private Point m_titlePressPosition;
    private ulong m_selectionVersion;
    private bool m_refreshPending = true;
    private bool m_projectionPending;
    private ulong? m_playHierarchyVersion;
    private PendingActionFeedback? m_pendingActionFeedback;
    private PendingActionSelection? m_pendingActionSelection;
    private (long registrations, long catalog, long assets)? m_typeIconRevision;

    internal EditorWorkbench(
        EditorInteractionRuntime runtime,
        AvaloniaViewport scene,
        AvaloniaViewport game,
        AvaloniaPresentationContext presentation,
        AvaloniaProjectPicker projects
    ) {
        m_runtime = runtime;
        EditorContext context = runtime.context;
        IEditorInteractionHost interactions = runtime.interactions;
        m_interactions = interactions;
        m_contentControls = new AvaloniaContentControls(interactions);
        m_presentation = presentation;
        m_projects = projects;
        AvaloniaPlatformWindow window = presentation.window;
        InitializeComponent();
        // Handle the empty title strip before Avalonia's pointer focus handler reaches the drag surface.
        TitleToolbar.AddHandler(PointerPressedEvent, OnTitleToolbarPressed, RoutingStrategies.Tunnel);
        WindowMinimize.IsEnabled = window.window.CanMinimize;
        UpdateWindowButtons();
        m_console = new AvaloniaConsole(() => m_pending.Enqueue(
            () => Execute(new EditorActionRequest(Inno.Editor.Diagnostics.EditorConsoleActionIDs.CLEAR))
        ));
        m_fileBrowser = new AvaloniaFileBrowser(interactions, m_pending.Enqueue, request => Execute(request));
        if (presentation.raiseSettingsDuringAssetDrag)
        {
            m_fileBrowser.assetDragChanged += UpdateSettingsDragOrder;
        }
        m_hierarchy = new AvaloniaHierarchy(
            interactions,
            m_pending.Enqueue,
            EnqueueSelection,
            (
                request,
                selectResult
            ) => Execute(request, selectResult: selectResult),
            message => Status.Text = message
        );
        m_editorModules = new AvaloniaEditorModules(
            runtime => DescribeModules(context, runtime),
            key => m_pending.Enqueue(() => SelectModule(key))
        );
        m_inspector = new AvaloniaInspector(
            context,
            interactions,
            presentation,
            m_pending.Enqueue,
            (
                request,
                confirmation
            ) => Execute(request, confirmation),
            () => m_refreshPending = true,
            () => Status.Text,
            message => Status.Text = message,
            m_fileBrowser.ResolveDraggedAsset,
            OpenCodeAsset,
            m_editorModules
        );
        this.sceneView = scene;
        this.gameView = game;
        m_dock = new AvaloniaWorkbenchDock(
            window,
            presentation.zoom,
            ViewportDock,
            LeftDock,
            RightDock,
            BottomDock,
            id => m_pending.Enqueue(() => _ = m_interactions.For("editor/global").Execute("editor/close-panel", id))
        );
        m_dock.RegisterRail(LeftDock, LeftRail);
        m_dock.RegisterRail(RightDock, RightRail);
        m_dock.RegisterRail(BottomDock, BottomRail);
    }

    internal AvaloniaConsole console => m_console;

    internal AvaloniaFileBrowser fileBrowser => m_fileBrowser;

    internal AvaloniaHierarchy hierarchy => m_hierarchy;

    internal AvaloniaInspector inspector => m_inspector;

    internal AvaloniaEditorModules editorModules => m_editorModules;

    internal AvaloniaStatistics statistics => m_statistics;

    internal AvaloniaViewport sceneView { get; }

    internal AvaloniaViewport gameView { get; }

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
            m_dock.Capture(force),
            windowState,
            m_presentation.zoom.percent
        );
    }

    internal void RestoreLayout(AvaloniaWorkbenchLayout layout)
    {
        m_presentation.zoom.SetPercent(layout.zoomPercent);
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
        m_inspector.keyboardCaptureChanged += SetNativeMenuKeyboardCapture;
        NativeMenu.SetMenu(window, m_nativeMenu);
        m_presentation.zoom.Attach(window);
        window.PropertyChanged += OnWindowPropertyChanged;
        m_interactions.events.dispatched += OnEditorEvent;
    }

    internal void CloseFloatingWindows() => m_dock.CloseWindows();

    internal void Disconnect()
    {
        m_inspector.FinishInspectorEdit(cancel: true);
        m_inspector.ClearPropertyDrawers();
        m_inspector.UpdatePropertyProjection(null);
        m_inspector.ResetSelectionLock();
        m_inspector.DisposeAnimationInspector();
        m_inspector.DisposeShaderInspector();
        m_interactions.events.dispatched -= OnEditorEvent;
        m_inspector.keyboardCaptureChanged -= SetNativeMenuKeyboardCapture;
        m_presentation.zoom.Detach(m_presentation.window.window);
        m_presentation.window.window.PropertyChanged -= OnWindowPropertyChanged;
        CloseWorkspaceWindows();
        m_progressWindow?.Close();
        m_extensionDialog?.Close();
        MainMenuEntry.ItemsSource = null;
        m_nativeMenuGestures.Clear();
        m_keyboardCapture = false;
        m_nativeMenu.Items.Clear();
        ClearPanels();
        m_themeSubscription?.Dispose();
        m_themeSubscription = null;
        m_projects.Retire();
        m_pending.Clear();
        m_pendingActionFeedback = null;
        m_pendingActionSelection = null;
    }

    internal void Advance(
        EditorContext context,
        IReadOnlyList<EditorPanelExtension> panels,
        IReadOnlyList<EditorModalExtension> modals
    ) {
        if (m_themeSubscription is null && m_interactions.TryGetModule(out EditorSettings? settings) && settings is not null)
        {
            ApplyTheme(settings);
            m_themeSubscription = settings.ListenChanges(ApplyTheme);
        }
        string projectDirectory = Path.TrimEndingDirectorySeparator(context.projectDirectory);
        string projectName = Path.GetFileName(projectDirectory);
        if (ProjectName.Text != projectName)
        {
            ProjectName.Text = projectName;
            ProjectInitial.Text = StringInfo.GetNextTextElement(projectName).ToUpperInvariant();
        }
        // The picker can finish after its action has already completed and refreshed the menu.
        bool canPick = m_projects.canPick;
        if (OpenProjectButton.IsEnabled != canPick)
        {
            OpenProjectButton.IsEnabled = canPick;
            m_menuNeedsRefresh = true;
        }
        UpdateHierarchyPlayState();
        while (m_pending.TryDequeue(out Action? action))
        {
            action();
        }
        if (m_projects.Advance(m_interactions, request => Execute(request)) is { } projectError)
        {
            Status.Text = projectError;
        }
        UpdateHierarchyPlayState();
        AdvanceWorkspaceToolbar();
        AdvanceSelection();
        AdvanceWorkspaceWindows(modals);
        AdvanceProgress(modals);
        AdvancePanels(context, panels);
        m_inspector.AdvanceShaderInspector();
        m_inspector.AdvanceAnimationAssetInspector();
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
            (long, long, long) revision = (icons.revision, icons.catalogVersion, icons.assetRevision);
            if (m_typeIconRevision != revision)
            {
                m_typeIconRevision = revision;
                m_hierarchy.RefreshIcons(icons);
                m_inspector.RefreshIcons(icons);
                if (m_interactions.selection.selectedTarget is string target
                    && target.StartsWith(ModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal)
                ) {
                    m_refreshPending = true;
                }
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

    private void AdvanceSelection()
    {
        if (m_interactions.TryGetModule(out SceneQueries? sceneQueries))
        {
            ulong? hierarchy = sceneQueries!.playHierarchyVersion;
            if (hierarchy != m_playHierarchyVersion)
            {
                // Entering or leaving Play replaces the presented documents; later publications only revise them.
                m_refreshPending |= !hierarchy.HasValue || !m_playHierarchyVersion.HasValue;
                m_projectionPending = true;
                m_playHierarchyVersion = hierarchy;
            }
        }
        string? selected = SelectedModule();
        string? locked = m_inspector.lockedModule;
        if (m_editorModules.Refresh(selected, locked is not null) || m_selectionVersion != m_interactions.selection.version)
        {
            if (selected is not null && !m_editorModules.Contains(selected)) m_interactions.SetSelection(null);
            if (locked is not null && !m_editorModules.Contains(locked)) m_inspector.ResetSelectionLock();
            if (selected is not null || locked is not null) m_refreshPending = true;
        }
        bool worldReady = m_hierarchy.playState is not (EditorPlayModeState.Preparing or EditorPlayModeState.Stopping);
        m_inspector.AdvancePropertyDrawers(
            worldReady && (m_inspector.isSelectionLocked || m_selectionVersion == m_interactions.selection.version)
        );
        if (worldReady && m_refreshPending)
        {
            m_refreshPending = false;
            m_projectionPending = false;
            RefreshHierarchy();
        }
        else if (worldReady && m_projectionPending)
        {
            m_projectionPending = false;
            RefreshHierarchy(projectionOnly: true);
        }
        else if (worldReady && m_selectionVersion != m_interactions.selection.version)
        {
            SyncSelection();
        }
        AdvanceActionFeedback();
        AdvanceActionSelection(sceneQueries);
        m_inspector.UpdatePropertyProjection(sceneQueries, worldReady);
    }

    private string? SelectedModule()
        => m_interactions.selection.selectedTarget is string key && key.StartsWith(ModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal)
           ? key
           : null;

    private void SelectModule(string? key)
    {
        if (key is null && SelectedModule() is null) return;
        if (key is not null && !m_editorModules.Read().Any(row => m_editorModules.KeyFor(row) == key))
        {
            return;
        }
        m_inspector.FinishInspectorEdit();
        m_interactions.SetSelection(key);
    }

    private void ApplyTheme(EditorSettings settings)
    {
        if (m_presentation.theme.available)
        {
            m_presentation.theme.isLight = settings.Get(LightThemeSetting.PATH).GetAsBoolean("value");
            m_menuNeedsRefresh = true;
        }
    }

    private IReadOnlyList<EditorModuleInfo> DescribeModules(
        EditorContext context,
        bool runtime
    ) {
        string scope = runtime ? "edit" : "editor";
        if (runtime && context.services.TryGet(out EditorPlayModeLoop? loop) && loop.sessionID != Guid.Empty)
        {
            scope = loop.sessionID.ToString("D");
        }
        var request = new EditorQueryRequest("modules/list", argumentJson: $"\"{scope}\"", count: 1000);
        return m_interactions.CaptureQuery(request).value as IReadOnlyList<EditorModuleInfo> ?? [];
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

    private void EnqueueSelection(Action select)
    {
        m_pending.Enqueue(select);
        // After native input unwinds, advance only the head selection before layout.
        // The frame drain owns any earlier edits and consumes anything left during a transition.
        Dispatcher.UIThread.Post(() =>
        {
            if (!m_pending.TryPeek(out Action? next) || !ReferenceEquals(next, select)
                || m_refreshPending || m_projectionPending || !m_hierarchy.IsEnabled
            ) {
                return;
            }
            m_runtime.RunPresentationCallback(AdvancePendingSelection);
        }, DispatcherPriority.Send);
    }

    private void AdvancePendingSelection()
    {
        UpdateHierarchyPlayState();
        m_pending.Dequeue()();
        if (m_selectionVersion != m_interactions.selection.version) AdvanceSelection();
    }

    private void UpdateHierarchyPlayState()
    {
        if (m_interactions.TryGetModule(out IEditorPlayMode? playMode) && playMode is not null
            && playMode.state != m_hierarchy.playState
        ) {
            m_hierarchy.playState = playMode.state;
            if (playMode.state == EditorPlayModeState.Playing)
            {
                _ = m_interactions.For("editor/global").Execute("editor/open-panel", GameViewPanel.ID);
            }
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
            // Virtual input only queues a device event. The next worker publication owns any scene changes.
            if (completed.action == "runtime/input") return;
            m_menuNeedsRefresh = true;
            // SyncSelection consumes the selection version. Selecting a row does not change the Play hierarchy.
            if (completed.action is AvaloniaHierarchy.SELECT or AvaloniaHierarchy.CLEAR_SELECTION) return;
            bool propertyEdit = completed.action is SceneActionIDs.SET_PROPERTY or SceneActionIDs.SET_PROPERTIES;
            bool projectedHistory = m_inspector.hasPlayProjection && completed.action is AvaloniaInspector.UNDO or AvaloniaInspector.REDO;
            if (projectedHistory || propertyEdit && (m_hierarchy.playState == EditorPlayModeState.Playing || m_inspector.isEditing))
            {
                // Play publishes hierarchy and property revisions separately. A local gesture refreshes on completion.
                RefreshHistoryButtons();
            }
            else if (m_inspector.hasPlayProjection && m_hierarchy.playState == EditorPlayModeState.Playing)
            {
                // The Worker publishes the outcome, so only a changed presentation rebuilds the Inspector.
                m_projectionPending = true;
            }
            else
            {
                m_refreshPending = true;
            }
        }
    }

    private void RefreshHierarchy(bool projectionOnly = false)
    {
        m_hierarchy.Refresh();
        SyncSelection(refreshLockedInspector: true, projectionOnly);
    }

    private void SyncSelection(
        bool refreshLockedInspector = false,
        bool projectionOnly = false
    ) {
        bool selectionChanged = m_selectionVersion != m_interactions.selection.version;
        m_selectionVersion = m_interactions.selection.version;
        m_menuNeedsRefresh |= !projectionOnly || selectionChanged;
        m_hierarchy.SyncSelection();
        // A concurrent hierarchy publication still needs to validate the locked target.
        m_inspector.RefreshSelection(refreshLockedInspector, projectionOnly && (!selectionChanged || m_inspector.isSelectionLocked));
        RefreshHistoryButtons();
    }

    private void RefreshHistoryButtons()
    {
        UndoButton.IsEnabled = m_inspector.isEditing || m_interactions.Query(new EditorActionRequest(AvaloniaInspector.UNDO)).canExecute;
        RedoButton.IsEnabled = m_interactions.Query(new EditorActionRequest(AvaloniaInspector.REDO)).canExecute;
    }

    private EditorActionResult Execute(
        EditorActionRequest request,
        string? confirmation = null,
        bool selectResult = false
    ) {
        m_inspector.FinishInspectorEdit();
        if (selectResult)
        {
            m_pendingActionSelection = null;
        }
        EditorActionResult result = m_interactions.Execute(request);
        if (result.completion is { } completion)
        {
            Status.Text = "Working…";
            m_pendingActionFeedback = new(
                request.action,
                confirmation,
                selectResult ? m_interactions.selection.version : null,
                completion
            );
            return result;
        }
        m_pendingActionFeedback = null;
        PresentActionResult(request.action, result, confirmation, selectResult);
        return result;
    }

    private void AdvanceActionFeedback()
    {
        if (m_pendingActionFeedback is not { completion.IsCompletedSuccessfully: true } pending)
        {
            return;
        }
        m_pendingActionFeedback = null;
        EditorActionResult result = pending.completion.Result;
        PresentActionResult(pending.action, result, pending.confirmation, selectResult: false);
        m_menuNeedsRefresh = true;
        if (pending.selectionVersion is { } version && version == m_interactions.selection.version
            && result.succeeded && result.objects.Count != 0
        ) {
            m_pendingActionSelection = new(result.objects[0], version);
        }
    }

    private void AdvanceActionSelection(SceneQueries? queries)
    {
        if (m_pendingActionSelection is not { } pending)
        {
            return;
        }
        if (!m_hierarchy.IsEnabled || pending.selectionVersion != m_interactions.selection.version)
        {
            m_pendingActionSelection = null;
            return;
        }
        if (queries?.FindHierarchyTarget(pending.reference) is not null)
        {
            m_pendingActionSelection = null;
            SelectActionResult(pending.reference);
        }
        else if (queries?.IsCurrentPlayReference(pending.reference) != true)
        {
            m_pendingActionSelection = null;
        }
    }

    private void PresentActionResult(
        string action,
        EditorActionResult result,
        string? confirmation,
        bool selectResult
    ) {
        Status.Text = result.succeeded ? confirmation : result.message;
        if (result.succeeded && action == AssetActionIDs.OPEN && result.objects.Count == 1)
        {
            OpenShaderGraph(result.objects[0]);
        }
        if (selectResult && result.succeeded && result.objects.Count != 0)
        {
            SelectActionResult(result.objects[0]);
        }
    }

    private void SelectActionResult(EditorObjectReference reference)
        => _ = m_interactions.Execute(new EditorActionRequest(AvaloniaHierarchy.SELECT, [reference]));

    private void OnTitleToolbarPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        Window window = m_presentation.window.window;
        if (
            args.Source != TitleDragArea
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
        args.Pointer.Capture(TitleDragArea);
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
        if (Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) >= TITLE_DRAG_THRESHOLD)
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
        WindowMaximizeIcon.Text = restore ? EditorIcon.RESTORE : EditorIcon.MAXIMIZE;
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
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(PickProjectAction.ID)));

    private void OnSave(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(SceneActionIDs.SAVE), "Saved"));

    private void OnUndo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaInspector.UNDO)));

    private void OnRedo(
        object? sender,
        RoutedEventArgs args
    ) => m_pending.Enqueue(() => Execute(new EditorActionRequest(AvaloniaInspector.REDO)));

    private sealed record PendingActionFeedback(
        string action,
        string? confirmation,
        ulong? selectionVersion,
        Task<EditorActionResult> completion
    );

    private readonly record struct PendingActionSelection(
        EditorObjectReference reference,
        ulong selectionVersion
    );
}
