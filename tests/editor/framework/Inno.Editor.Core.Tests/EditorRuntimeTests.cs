using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Testing.Diagnostics;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests : IDisposable
{
    private readonly string m_projectRoot = Path.Combine(Path.GetTempPath(), "InnoEditorRuntimeTests", Guid.NewGuid().ToString("N"));
    private readonly DiagnosticHub m_diagnostics = new();
    private readonly LogRouter m_logs = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IdentityAllocator m_secondaryIdentities = new();
    private readonly IDisposable m_diagnosticScope;
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly EditorInteractionRuntime m_runtime;

    public EditorRuntimeTests()
    {
        Directory.CreateDirectory(Path.Combine(m_projectRoot, "Assets"));
        m_diagnosticScope = m_diagnostics.EnterScope();
        m_modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorRuntimeTests).Assembly) }
        );
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        TestModule.startCount = 0;
        TestModule.stopCount = 0;
        TestModule.stateValue = 0;
        TestModule.restoredStateValue = 0;
        TestModule.rebuildDuringRestore = false;
        TestModule.captureFailure = false;
        TestModule.throwOnStart = false;
        TestModule.throwOnStop = false;
        TestModule.pendingStops = 0;
        TestPanel.openCount = 0;
        TestPanel.closeCount = 0;
        TestPanel.pendingCloses = 0;
        TestPanel.throwOnOpen = false;
        TestPanel.throwOnClose = false;
        TestPanel.attachCount = 0;
        TestPanel.detachCount = 0;
        TestPanel.firstAttachPrecededModuleStart = false;
        DeferredAction.executeCount = 0;
        NeutralHistoryHandler.value = 0;
        UpdateBarrierModule.block = false;
        UpdateBarrierModule.throwWhenRead = false;
        UpdateBarrierModule.barrierReadCount = 0;
        FollowingUpdateModule.updateCount = 0;
        TestPanel.throwFromWindowPadding = false;
        TestPanel.throwOnAttach = false;
        TestPanel.throwOnDetach = false;
        TestPanel.pendingDetaches = 0;
        MultiShortcutAction.executeCount = 0;
        ParameterizedShortcutAction.executeCount = 0;
        ParameterizedShortcutAction.received = string.Empty;
        TestShortcutArguments.value = null;
        TestShortcutArguments.capturing = null;
        TestShortcutArguments.captureCount = 0;
        TestShortcutArguments.disposeCount = 0;
        ToolbarAction.isChecked = false;
        ToolbarAction.executeCount = 0;
        MetadataAction.targetTypeReadCount = 0;
        MetadataAction.throwWhenRead = false;
        NeutralHistoryHandler.rejectUndo = false;
        ADisposeObserverModule.historyAvailableDuringStop = false;
        ADisposeObserverModule.historyDisposedDuringDispose = false;
        ADisposeObserverModule.disposeCount = 0;
        ZThrowingDisposeModule.disposeCount = 0;
        ZThrowingDisposeModule.throwOnDispose = false;
        ShutdownOrder.events.Clear();
        m_runtime = CreateRuntime(new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")));
        m_runtime.Start();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_types.Dispose();
        m_logs.Dispose();
        m_diagnosticScope.Dispose();
        m_modules.Dispose();
        if (Directory.Exists(m_projectRoot))
        {
            Directory.Delete(m_projectRoot, recursive: true);
        }
    }

    [Fact]
    public void RetiringOlderRuntimeDetachesItsJournalAndLeavesTheNewerRuntimeActive()
    {
        IEditorInteractionHost older = m_runtime.interactions;
        using EventHub observations = older.events.CreateHub();
        EditorActionCompletedEvent? completion = null;
        observations.Listen<EditorActionCompletedEvent>(value => completion = value);
        Assert.True(older.Execute(new EditorActionRequest("tests.deferred")).succeeded);
        Assert.NotNull(completion);
        Assert.True(older.eventJournal.latestCursor > 0);

        using EditorInteractionRuntime newer = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        newer.Start();
        m_runtime.Dispose();
        long retiredCursor = older.eventJournal.latestCursor;
        older.events.Emit(completion);
        Assert.Equal(retiredCursor, older.eventJournal.latestCursor);

        long activeCursor = newer.interactions.eventJournal.latestCursor;
        Assert.True(newer.interactions.Execute(new EditorActionRequest("tests.deferred")).succeeded);
        Assert.True(newer.interactions.eventJournal.latestCursor > activeCursor);
        Assert.Equal(retiredCursor, older.eventJournal.latestCursor);
    }

    [Fact]
    public void FeatureLookupReturnsOnlyStartedNonQuarantinedModules()
    {
        Assert.True(m_runtime.interactions.TryGetModule<TestModule>(out TestModule? first));
        Assert.NotNull(first);
        Assert.True(m_runtime.interactions.TryGetModule<TestModule>(out TestModule? again));
        Assert.Same(first, again);
        UpdateBarrierModule.throwWhenRead = true;
        m_runtime.Update(new EditorFrame());
        Assert.False(m_runtime.interactions.TryGetModule<UpdateBarrierModule>(out UpdateBarrierModule? quarantined));
        Assert.Null(quarantined);
        Assert.False(m_runtime.context.modules.TryGet<UpdateBarrierModule>(out _));
    }

    [Fact]
    public void ModuleContextResolvesStartedDependenciesDuringStartupAndShutdown()
    {
        IEditorModules modules = m_runtime.context.modules;
        ADisposeObserverModule consumer = modules.Get<ADisposeObserverModule>();
        Assert.Same(modules.Get<TestModule>(), consumer.startedDependency);
        Assert.False(consumer.foundSelfDuringStart);
        Assert.False(modules.TryGet<IEditorModules>(out _));
        m_runtime.Dispose();
        Assert.True(consumer.foundDependencyDuringStop);
        Assert.True(consumer.foundSelfDuringStop);
        Assert.False(modules.TryGet<TestModule>(out _));
    }

    [Fact]
    public void ContextExposesTheWorkspacesSharedCapabilities()
    {
        EditorContext context = m_runtime.context;
        Assert.Same(m_runtime.interactions, context.actions);
        Assert.Same(m_runtime.interactions, context.queries);
        Assert.Same(m_runtime.interactions.documents, context.documents);
        Assert.Same(m_runtime.interactions.history, context.history);
    }

    [Fact]
    public void InteractionRuntimeInjectsOneStableAssignableHostService()
    {
        var service = new TestHostService();
        HostServicePanel.current = null;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            service
        );
        runtime.Start();
        Assert.Contains(runtime.panels, static panel => panel.id == "tests.host-service");
        Assert.Same(service, HostServicePanel.current);
    }

    [Fact]
    public void InteractionRuntimeRejectsExtensionWhenHostServiceIsUnavailable()
    {
        HostServicePanel.current = null;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        runtime.Start();
        Assert.DoesNotContain(runtime.panels, static panel => panel.id == "tests.host-service");
        Assert.Null(HostServicePanel.current);
    }

    [Fact]
    public void InteractionCommandsRejectEmptyIdentifiers()
    {
        Assert.Throws<ArgumentException>(() => m_runtime.interactions.For(string.Empty));
        Assert.False(m_runtime.interactions.For("editor/global").Execute("editor/toggle-panel", " ").succeeded);
        Assert.False(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", " ").succeeded);
        Assert.False(m_runtime.interactions.For("editor/global").Execute("editor/close-panel", " ").succeeded);
    }

    [Fact]
    public void PanelOpenAndCloseOperationsAreIdempotentAndRequestFocus()
    {
        EditorPanelExtension panel = Assert.Single(m_runtime.panels.Where(static candidate => candidate.id == "tests.panel"));
        Assert.False(panel.isOpen);
        Assert.True(m_runtime.interactions.For("tests/global").Execute("editor/open-panel", "tests.panel").succeeded);
        Assert.True(m_runtime.interactions.For("tests/global").Execute("editor/open-panel", "tests.panel").succeeded);
        Assert.True(panel.isOpen);
        Assert.True(panel.TakeFocusRequest());
        Assert.False(panel.TakeFocusRequest());
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/close-panel", "tests.panel").succeeded);
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/close-panel", "tests.panel").succeeded);
        Assert.False(panel.isOpen);
        Assert.False(panel.TakeFocusRequest());
        Assert.False(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", "tests.missing-panel").succeeded);
    }

    [Fact]
    public void DocumentHostOpensOneInstanceAndRequiresExplicitDirtyCloseDecision()
    {
        IEditorDocumentService documents = m_runtime.interactions.documents;
        var provider = new TestDocumentProvider();
        using IDisposable lease = documents.RegisterProvider(provider);
        Guid assetID = Guid.NewGuid();
        EditorDocumentContext opened = documents.Open("./Assets/Hero.ispriteatlas2d", assetID);
        EditorDocumentContext focused = documents.Open("Assets/OtherName.ispriteatlas2d", assetID);
        documents.SetDirty(opened.documentID);
        Assert.Same(opened, focused);
        Assert.Equal("Assets/OtherName.ispriteatlas2d", opened.assetPath);
        Assert.Equal("OtherName.ispriteatlas2d", opened.title);
        Assert.True(opened.isDirty);
        Assert.False(documents.Close(opened.documentID, EditorDocumentCloseMode.Cancel));
        Assert.Single(documents.documents);
        Assert.True(documents.Close(opened.documentID, EditorDocumentCloseMode.Save));
        Assert.Empty(documents.documents);
        Assert.Equal(1, provider.saveCount);
        Assert.Equal(1, provider.closeCount);
    }

    [Fact]
    public void DocumentPathReassignmentRetiresOnlyCleanStaleOwner()
    {
        IEditorDocumentService documents = m_runtime.interactions.documents;
        var provider = new TestDocumentProvider();
        using IDisposable lease = documents.RegisterProvider(provider);
        const string PATH = "Assets/Shared.ispriteatlas2d";
        EditorDocumentContext first = documents.Open(PATH, Guid.NewGuid());
        EditorDocumentContext replacement = documents.Open(PATH, Guid.NewGuid());
        Assert.NotSame(first, replacement);
        Assert.Single(documents.documents);
        Assert.Equal(1, provider.closeCount);
        documents.SetDirty(replacement.documentID);
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => documents.Open(PATH, Guid.NewGuid()));
        Assert.Contains("unsaved changes", failure.Message, StringComparison.Ordinal);
        Assert.Same(replacement, Assert.Single(documents.documents));
    }

    [Fact]
    public void DocumentStateSurvivesProviderGenerationReplacement()
    {
        IEditorDocumentService documents = m_runtime.interactions.documents;
        var firstProvider = new TestDocumentProvider();
        IDisposable firstLease = documents.RegisterProvider(firstProvider);
        EditorDocumentContext opened = documents.Open("Assets/World.itilemap2d", Guid.NewGuid());
        opened.SetViewParameter("zoom", "2.5");
        documents.SetDirty(opened.documentID);
        firstLease.Dispose();
        Assert.False(opened.isProviderAvailable);
        Assert.False(documents.Save(opened.documentID));
        var replacement = new TestDocumentProvider();
        using IDisposable replacementLease = documents.RegisterProvider(replacement);
        Assert.True(opened.isProviderAvailable);
        Assert.Equal(1, replacement.openCount);
        EditorDocumentContext restored = Assert.Single(documents.documents);
        Assert.True(restored.TryGetViewParameter("zoom", out string zoom));
        Assert.Equal("2.5", zoom);
        Assert.True(documents.Close(opened.documentID, EditorDocumentCloseMode.Discard));
    }

    [Fact]
    public void ViewportToolCapturesOnePointerAndCommitsOneGestureTransaction()
    {
        IEditorHistory history = m_runtime.interactions.history;
        var coordinates = new TestViewportCoordinates();
        var tool = new TestViewportTool();
        using var session = new EditorViewportToolSession(m_runtime.interactions, coordinates);
        session.SetTool(tool);
        var down = new EditorViewportPointerEvent(
            7,
            EditorViewportPointerPhase.Down,
            new Vector2(2f, 3f),
            coordinates.ScreenToWorld(new Vector2(2f, 3f)),
            0,
            KeyModifier.None
        );
        Assert.True(session.HandlePointer(down));
        Assert.False(
            session.HandlePointer(new EditorViewportPointerEvent(8, EditorViewportPointerPhase.Move, default, default, 0, KeyModifier.None))
        );
        Assert.True(
            session.HandlePointer(
                new EditorViewportPointerEvent(
                    7,
                    EditorViewportPointerPhase.Up,
                    down.screenPosition,
                    down.worldPosition,
                    0,
                    KeyModifier.None
                )
            )
        );
        Assert.Equal(1, tool.downCount);
        Assert.Equal(1, tool.upCount);
        Assert.True(history.canUndo);
        Assert.Equal("Paint Tile", history.undoName);
        Assert.True(history.Undo().succeeded);
        Assert.Equal(0, NeutralHistoryHandler.value);
    }

    [Fact]
    public void RuntimeDiscoversModulesAndPanelsWithoutRegistrationCalls()
    {
        Assert.True(TestModule.startCount > 0);
        Assert.True(TestPanel.attachCount > 0);
        Assert.False(TestPanel.firstAttachPrecededModuleStart);
        Assert.True(m_runtime.panelCount >= 1);
    }

    [Fact]
    public void StatisticsUseStableReplacementAndOneFrameOrderHandoff()
    {
        EditorStatistics statistics = m_runtime.context.statistics;
        var id = new EditorStatisticID("tests.statistics.frame-time");
        var groupID = new EditorStatisticGroupID("tests.statistics");
        statistics.Publish(new EditorStatistic(id, groupID, "Tests", "Frame Time", "10 ms"));
        statistics.Publish(new EditorStatistic(id, groupID, "Tests", "Frame Time", "8 ms"));
        Assert.Equal("8 ms", Assert.Single(statistics.GetSnapshot()).value);
        m_runtime.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        Assert.Equal("8 ms", Assert.Single(statistics.GetSnapshot()).value);
        m_runtime.Update(new EditorFrame(0.016f, 0.032f, isFocused: true));
        Assert.Empty(statistics.GetSnapshot());
    }

    [Fact]
    public void BlockingModuleDefersOnlyModulesOrderedAfterIt()
    {
        UpdateBarrierModule.block = true;
        m_runtime.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        Assert.Equal(0, FollowingUpdateModule.updateCount);
        UpdateBarrierModule.block = false;
        m_runtime.Update(new EditorFrame(0.016f, 0.032f, isFocused: true));
        Assert.Equal(1, FollowingUpdateModule.updateCount);
    }

    [Fact]
    public void ThrowingModuleBarrierIsQuarantinedWithoutStoppingFollowingModules()
    {
        UpdateBarrierModule.throwWhenRead = true;
        m_runtime.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        m_runtime.Update(new EditorFrame(0.016f, 0.032f, isFocused: true));
        Assert.Equal(1, UpdateBarrierModule.barrierReadCount);
        Assert.Equal(2, FollowingUpdateModule.updateCount);
    }

    [Fact]
    public void ActionResolutionPrefersExactAreaAndTarget()
    {
        var target = new DerivedTarget();
        EditorActionPresentation exact = m_runtime.interactions.For("tests/special", target).Describe("tests.resolve");
        EditorActionPresentation fallback = m_runtime.interactions.For("tests/other", target).Describe("tests.resolve");
        Assert.Equal("area", exact.displayName);
        Assert.Equal("base", fallback.displayName);
    }

    [Fact]
    public void ActionTypeMetadataIsCapturedOnceAndNeverReadOnTheRoutingPath()
    {
        int readsAfterCatalogBuild = MetadataAction.targetTypeReadCount;
        MetadataAction.throwWhenRead = true;
        try
        {
            EditorInteraction interaction = m_runtime.interactions.For("tests/action-metadata", new BaseTarget());
            Assert.True(interaction.Query("tests.action-metadata").canExecute);
            Assert.True(interaction.Execute("tests.action-metadata").accepted);
            Assert.True(interaction.Query("tests.action-metadata").canExecute);
        }
        finally
        {
            MetadataAction.throwWhenRead = false;
        }

        Assert.Equal(readsAfterCatalogBuild, MetadataAction.targetTypeReadCount);
    }

    [Fact]
    public void QueuedActionExecutesAtRuntimeSafePoint()
    {
        m_runtime.interactions.For("tests/other").Enqueue("tests.deferred");
        Assert.Equal(0, DeferredAction.executeCount);
        m_runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(1, DeferredAction.executeCount);
    }

    [Fact]
    public void BuiltInUndoAndRedoActionsExposeHistoryThroughMenusAndShortcuts()
    {
        NeutralHistoryHandler.value = 1;
        m_runtime.interactions.history.RecordApplied("Change Test Value", NeutralHistoryHandler.CreateChange(before: 0, after: 1));
        EditorInteraction global = m_runtime.interactions.For("editor/global");
        EditorActionAvailability undo = global.Query("editor/undo");
        Assert.True(undo.canExecute);
        Assert.Equal("Undo Change Test Value", global.Describe("editor/undo").displayName);
        Assert.True(global.Execute("editor/undo").accepted);
        Assert.Equal(0, NeutralHistoryHandler.value);
        EditorActionAvailability redo = global.Query("editor/redo");
        Assert.True(redo.canExecute);
        Assert.Equal("Redo Change Test Value", global.Describe("editor/redo").displayName);
        Assert.True(global.Execute("editor/redo").accepted);
        Assert.Equal(1, NeutralHistoryHandler.value);
    }

    [Fact]
    public void MissingHistoryHandlerCreatesAnExplicitBarrier()
    {
        m_runtime.interactions.history.RecordApplied(
            "Unavailable Change",
            new EditorHistoryChange("tests/missing-history-handler", EditorHistoryPayload.FromBytes([1, 2, 3]))
        );
        Assert.False(m_runtime.interactions.history.canUndo);
        Assert.Contains("tests/missing-history-handler", m_runtime.interactions.history.undoUnavailableReason);
        Assert.False(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal("Unavailable Change", m_runtime.interactions.history.undoName);
    }

    [Fact]
    public void LargeNeutralPayloadSpillsToTheBoundedSessionDiskStore()
    {
        NeutralHistoryHandler.value = 32;
        var bytes = new byte[128 * 1024];
        BitConverter.GetBytes(9).CopyTo(bytes, 0);
        BitConverter.GetBytes(32).CopyTo(bytes, sizeof(int));
        m_runtime.interactions.history.RecordApplied(
            "Large Neutral Change",
            new EditorHistoryChange(NeutralHistoryHandler.KIND, EditorHistoryPayload.FromBytes(bytes))
        );
        Assert.Equal(0, m_runtime.interactions.history.residentBytes);
        Assert.Equal(bytes.LongLength, m_runtime.interactions.history.diskBytes);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(9, NeutralHistoryHandler.value);
    }

    [Fact]
    public void AttributeMenusSupportArbitraryDepthAndDynamicEntries()
    {
        EditorMenuModel menu = m_runtime.interactions.For("tests/menu").BuildMenu();
        EditorMenuItem tools = Assert.Single(menu.items);
        Assert.Equal("Tools", tools.label);
        EditorMenuItem create = Assert.Single(tools.children);
        Assert.Equal("Create", create.label);
        Assert.Equal(["Asset", "Libraries", "Generated"], create.children.Select(static item => item.label));
        EditorMenuItem libraries = Assert.Single(create.children.Where(static item => item.label == "Libraries"));
        Assert.True(libraries.separatorBefore);
        Assert.False(tools.separatorBefore);
        Assert.False(create.separatorBefore);
        Assert.Equal("Function", Assert.Single(libraries.children).label);
    }

    [Fact]
    public void ToolbarResolvesContextualIconTooltipStateAndDispatch()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/toolbar");
        EditorToolbarItem initial = Assert.Single(interaction.BuildToolbar().items);
        Assert.Equal("tests.toolbar", initial.actionID);
        Assert.Equal(EditorToolbarIcon.Play, initial.icon);
        Assert.Equal("Start Runtime", initial.tooltip);
        Assert.False(initial.presentation.isChecked);
        ToolbarAction.isChecked = true;
        EditorToolbarItem active = Assert.Single(interaction.BuildToolbar().items);
        Assert.Equal(EditorToolbarIcon.Stop, active.icon);
        Assert.Equal("Stop Runtime", active.tooltip);
        Assert.True(active.presentation.isChecked);
        interaction.Enqueue(active.actionID);
        m_runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(1, ToolbarAction.executeCount);
    }

    [Fact]
    public void SharedToggleActionUpdatesPanelVisibility()
    {
        EditorPanelExtension panel = Assert.Single(m_runtime.panels.Where(static panel => panel.id == "tests.panel"));
        Assert.False(panel.isOpen);
        EditorInteraction global = m_runtime.interactions.For("editor/global");
        Assert.True(global.Execute("editor/toggle-panel", panel.id).succeeded);
        Assert.True(panel.isOpen);
        Assert.True(global.Execute("editor/toggle-panel", panel.id).succeeded);
        Assert.False(panel.isOpen);
    }

    [Fact]
    public void ProductKeyboardPolicyControlsDiscoveryLabelsAndShortcutDispatch()
    {
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Super, "Cmd"))
        );
        runtime.Start();
        NeutralHistoryHandler.value = 1;
        runtime.interactions.history.RecordApplied("Change Test Value", NeutralHistoryHandler.CreateChange(before: 0, after: 1));
        EditorInteraction global = runtime.interactions.For("editor/global");
        global.Focus();
        Assert.True(global.TryGetShortcut("editor/undo", out HotKeyGesture gesture));
        Assert.Equal(KeyModifier.Super, gesture.modifiers);
        Assert.Equal("Cmd+Z", gesture.ToString());
        runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.Z, KeyModifier.Control));
        Assert.Equal(1, NeutralHistoryHandler.value);
        runtime.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.Z, KeyModifier.Super));
        Assert.Equal(0, NeutralHistoryHandler.value);
        Assert.True(runtime.interactions.history.canRedo);
    }

    [Fact]
    public void ExplicitArgumentsAreValidatedWithoutPresentationState()
    {
        var target = new InteractionTarget();
        EditorInteraction interaction = m_runtime.interactions.For("tests/other", target);
        EditorActionResult rejected = interaction.Execute("tests.interaction", string.Empty);
        Assert.Equal(EditorActionStatus.Unavailable, rejected.status);
        Assert.Equal("A name is required.", rejected.message);
        Assert.Null(target.committedValue);
        Assert.True(interaction.Execute("tests.interaction", "Renamed").succeeded);
        Assert.Equal("Renamed", target.committedValue);
    }

    [Fact]
    public void ChangingSelectionNotifiesOwnedTransientEditorsBeforeMutation()
    {
        var target = new InteractionTarget();
        Assert.True(m_runtime.interactions.For("tests/other", target).Select());
        using EventHub operations = m_runtime.interactions.events.CreateHub();
        object? selectedBefore = null;
        operations.Listen<EditorOperationPreparingEvent>(_ => selectedBefore = m_runtime.interactions.selection.selectedTarget);
        var replacement = new DerivedTarget();
        m_runtime.interactions.SetSelection(replacement);
        Assert.Same(target, selectedBefore);
        Assert.Same(replacement, m_runtime.interactions.selection.selectedTarget);
        operations.Dispose();
        m_runtime.interactions.SetSelection(target);
        Assert.Same(target, selectedBefore);
    }

    [Fact]
    public void SelectionAndFocusUseTheLightweightAreaHandle()
    {
        var target = new DerivedTarget();
        EditorInteraction interaction = m_runtime.interactions.For("tests/other", target);
        interaction.Focus();
        Assert.Equal("tests/other", m_runtime.interactions.focusedArea);
        Assert.Same(target, m_runtime.interactions.focusedTarget);
        Assert.True(interaction.Select());
        Assert.Same(target, m_runtime.interactions.selection.selectedTarget);
        Assert.True(interaction.isSelected);
        Assert.True(m_runtime.interactions.For("tests/other").Select());
        Assert.Null(m_runtime.interactions.selection.selectedTarget);
        Assert.Null(typeof(EditorSelectionState).GetMethod("Select"));
        Assert.Null(typeof(EditorSelectionState).GetMethod("Clear"));
    }

    [Fact]
    public void IdentityResolutionUsesTheOwningDomain()
    {
        DragSource primary = Register(new DragSource());
        var secondary = new DragSource();
        Assert.True(m_secondaryIdentities.Register(secondary));
        RuntimeIdentity primaryIdentity = primary.identity.runtimeIdentity!.Value;
        RuntimeIdentity secondaryIdentity = secondary.identity.runtimeIdentity!.Value;
        Assert.True(m_runtime.interactions.TryResolveIdentity(primaryIdentity, out IdentityObject? primaryResult));
        Assert.Same(primary, primaryResult);
        Assert.True(m_runtime.interactions.TryResolveIdentity(secondaryIdentity, out IdentityObject? secondaryResult));
        Assert.Same(secondary, secondaryResult);
        Assert.True(
            m_runtime.interactions.TryResolveIdentity(
                secondaryIdentity.domainID,
                secondary.identity.persistentID,
                out IdentityObject? persistentResult
            )
        );
        Assert.Same(secondary, persistentResult);
        var crossDomainAlias = new RuntimeIdentity(secondaryIdentity.domainID, primaryIdentity.runtimeID);
        Assert.NotSame(primary, m_runtime.interactions.TryResolveIdentity(crossDomainAlias, out IdentityObject? alias) ? alias : null);
        Guid persistentID = secondary.identity.persistentID;
        Assert.True(m_secondaryIdentities.Unregister(secondary));
        var replacement = new DragSource();
        Assert.True(m_secondaryIdentities.Register(replacement, persistentID));
        Assert.True(
            m_runtime.interactions.TryResolveIdentity(secondaryIdentity.domainID, persistentID, out IdentityObject? replacementResult)
        );
        Assert.Same(replacement, replacementResult);
    }

    [Fact]
    public void TypedDropRoutesAndCancelsItsManagedSession()
    {
        DragSource supersededSource = Register(new DragSource());
        DragSource source = Register(new DragSource());
        var target = new DropTarget();
        var data = new EditorDragData(source, "source");
        RuntimeIdentity supersededIdentity = m_runtime.interactions
            .For("tests/other", supersededSource)
            .BeginDrag(new EditorDragData(supersededSource, "superseded"));
        RuntimeIdentity identity = m_runtime.interactions.For("tests/other", source).BeginDrag(data);
        EditorInteraction dropTarget = m_runtime.interactions.For("tests/drop", target);
        Assert.NotEqual(supersededIdentity, identity);
        Assert.False(m_runtime.interactions.TryGetDragSource(supersededIdentity, out _));
        Assert.True(dropTarget.QueryDrop(identity, EditorDropPlacement.Into).canDrop);
        Assert.True(m_runtime.interactions.TryGetDragSource(identity, out _));
        EditorDropResult result = dropTarget.Drop(identity, EditorDropPlacement.Into);
        Assert.True(result.accepted, $"Drop target invoked: {target.wasDropped}.");
        Assert.True(target.wasDropped);
        Assert.False(m_runtime.interactions.TryGetDragSource(identity, out _));
    }

    [Fact]
    public void UnregisteredDragSourceCancelsTheManagedSession()
    {
        DragSource source = Register(new DragSource());
        RuntimeIdentity identity = m_runtime.interactions.For("tests/drag", source).BeginDrag(new EditorDragData(source, "source"));
        Assert.True(m_identities.Unregister(source));
        Assert.False(m_runtime.interactions.TryGetDragSource(identity, out _));
        Assert.False(m_runtime.interactions.TryGetDragSource(identity, out _));
    }

    [Fact]
    public void ThrowingPanelPresentationPropertyQuarantinesOnlyThatPanel()
    {
        TestPanel.throwFromWindowPadding = true;
        EditorPanelExtension panel = Assert.Single(m_runtime.panels.Where(static value => value.id == "tests.panel"));
        Assert.False(panel.TryGetWindowPresentation(out _, out _, out _));
        Assert.False(panel.isOpen);
    }

    [Fact]
    public void ShutdownDetachesPanelsBeforeStoppingModulesThenDisposesInteractionsAndExtensions()
    {
        ZThrowingDisposeModule.throwOnDispose = true;
        AggregateException failure = Assert.Throws<AggregateException>(m_runtime.Dispose);
        Assert.Contains("Injected extension disposal failure", failure.ToString());
        Assert.Equal(GenerationState.Faulted, m_modules.generations.state);
        Assert.Throws<InvalidOperationException>(() => m_modules.generations.EnsureReady("reload after failed extension retirement"));
        Assert.True(ADisposeObserverModule.historyAvailableDuringStop);
        Assert.True(ADisposeObserverModule.historyDisposedDuringDispose);
        Assert.True(ShutdownOrder.events.IndexOf("panel.detach") < ShutdownOrder.events.IndexOf("module.stop"));
        Assert.Equal(1, ADisposeObserverModule.disposeCount);
        Assert.Equal(1, ZThrowingDisposeModule.disposeCount);
    }

    [Fact]
    public void FailedModuleStartIsStoppedBeforeCandidateDisposal()
    {
        m_runtime.Dispose();
        int stops = TestModule.stopCount;
        TestModule.throwOnStart = true;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        try
        {
            Assert.Throws<InvalidOperationException>(runtime.Start);
            Assert.Equal(stops + 1, TestModule.stopCount);
            Assert.Equal(GenerationState.Ready, m_modules.generations.state);
        }
        finally
        {
            TestModule.throwOnStart = false;
        }
    }

    [Fact]
    public void FailedPanelAttachmentIsCompensatedBeforeItIsQuarantined()
    {
        m_runtime.Dispose();
        int detaches = TestPanel.detachCount;
        TestPanel.throwOnAttach = true;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        try
        {
            runtime.Start();
            Assert.Equal(detaches + 1, TestPanel.detachCount);
            Assert.DoesNotContain(runtime.panels, static panel => panel.id == "tests.panel");
            Assert.Equal(GenerationState.Ready, m_modules.generations.state);
            runtime.Dispose();
            Assert.Equal(detaches + 1, TestPanel.detachCount);
        }
        finally
        {
            TestPanel.throwOnAttach = false;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LifecycleFailureIsReportedAfterAllCompletedStagesAndFaultsAdmission(bool panelFailure)
    {
        TestModule.throwOnStop = !panelFailure;
        TestPanel.throwOnDetach = panelFailure;
        try
        {
            AggregateException failure = Assert.Throws<AggregateException>(m_runtime.Dispose);
            Assert.Contains(panelFailure ? "Injected panel detach failure" : "Injected module stop failure", failure.ToString());
            Assert.Equal(1, TestModule.stopCount);
            Assert.Equal(1, TestPanel.detachCount);
            Assert.Equal(1, ADisposeObserverModule.disposeCount);
            Assert.Equal(GenerationState.Faulted, m_modules.generations.state);
            m_runtime.Dispose();
            Assert.Equal(1, TestModule.stopCount);
        }
        finally
        {
            TestModule.throwOnStop = false;
            TestPanel.throwOnDetach = false;
        }
    }

    [Fact]
    public void PendingPanelAndModuleDrainBeforeHistoryAndExtensionResourcesAreDisposed()
    {
        TestPanel.pendingDetaches = 2;
        TestModule.pendingStops = 2;
        m_runtime.Dispose();
        Assert.Equal(3, TestPanel.detachCount);
        Assert.Equal(3, TestModule.stopCount);
        Assert.True(ADisposeObserverModule.historyAvailableDuringStop);
        Assert.True(ADisposeObserverModule.historyDisposedDuringDispose);
        Assert.Equal(1, ADisposeObserverModule.disposeCount);
        Assert.Equal(GenerationState.Ready, m_modules.generations.state);
        Assert.Equal(
            new[] { "panel.detach", "panel.detach", "panel.detach", "module.stop", "module.stop", "module.stop" },
            ShutdownOrder.events.Where(static value => value is "panel.detach" or "module.stop")
        );
    }

    [Fact]
    public void RebuildRetainsHostExtensionsInsteadOfRestartingModules()
    {
        int starts = TestModule.startCount;
        int attaches = TestPanel.attachCount;
        m_types.Rebuild();
        _ = m_runtime.panelCount;
        Assert.Equal(starts, TestModule.startCount);
        Assert.Equal(attaches, TestPanel.attachCount);
    }

    [Fact]
    public void ModuleStateAndPanelVisibilityRestoreForTheSameProject()
    {
        TestModule.stateValue = 42;
        EditorPanelExtension panel = Assert.Single(m_runtime.panels.Where(static value => value.id == "tests.panel"));
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).succeeded);
        m_runtime.Update(new EditorFrame(0.016f, 3f, isFocused: true));
        m_runtime.Dispose();
        string settingsPath = Path.Combine(m_projectRoot, "editor.ini");
        Assert.True(File.Exists(settingsPath));
        string document = File.ReadAllText(settingsPath);
        Assert.Contains("[InnoEditor][Module.tests.state]", document);
        Assert.DoesNotContain("[InnoEditor][Module.tests.update-barrier]", document);
        using EditorInteractionRuntime restored = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        restored.Start();
        Assert.Equal(42, TestModule.restoredStateValue);
        Assert.True(Assert.Single(restored.panels.Where(static value => value.id == "tests.panel")).isOpen);
    }

    [Fact]
    public void ModulePropertiesAndManualStateRestoreAtTheirRespectiveLifecycleStages()
    {
        m_runtime.Dispose();
        using var serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        using (EditorInteractionRuntime first = CreateRuntime(context, serialization))
        {
            first.Start();
            context.modules.Get<TestModule>().configuration = 73;
            TestModule.stateValue = 42;
            first.SaveState();
        }
        var reopened = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        Assert.True(reopened.TryGetLayoutSection("Module.tests.state", out IReadOnlyDictionary<string, string> values));
        var previousValues = new Dictionary<string, string>(values) { ["@inno.property.removedProperty"] = "obsolete" };
        reopened.SetLayoutSection("Module.tests.state", previousValues);
        TestModule.configurationAtStart = 0;
        TestModule.restoredStateValue = 0;
        using EditorInteractionRuntime restored = CreateRuntime(reopened, serialization);

        restored.Start();
        restored.SaveState();

        Assert.Equal(73, TestModule.configurationAtStart);
        Assert.Equal(42, TestModule.restoredStateValue);
        Assert.True(reopened.TryGetLayoutSection("Module.tests.state", out IReadOnlyDictionary<string, string> captured));
        Assert.DoesNotContain("@inno.property.removedProperty", captured.Keys);
        Assert.DoesNotContain("Module.tests.update-barrier", reopened.GetLayoutSectionNames());
    }

    [Fact]
    public void MalformedModuleStateValueUsesTheExtensionFallback()
    {
        m_runtime.Dispose();
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        context.SetLayoutSection("Module.tests.state", new Dictionary<string, string> { ["value"] = "not-json" });
        context.SaveLayout();
        TestModule.restoredStateValue = -1;
        using EditorInteractionRuntime restored = CreateRuntime(context);
        restored.Start();
        Assert.Equal(0, TestModule.restoredStateValue);
    }

    [Fact]
    public void ExtensionStateCaptureFailurePublishesCurrentDiagnosticUntilRetrySucceeds()
    {
        var sink = new TestDiagnosticSink();
        m_diagnostics.RegisterSink(sink);
        try
        {
            TestModule.captureFailure = true;
            m_runtime.Update(new EditorFrame(0.016f, 3f, isFocused: true));
            DiagnosticReport report = Assert.Single(
                sink.reports.Values.Where(static value => value.source.displayName == "Editor State Capture")
            );
            Assert.Equal("EDITOR-STATE-CAPTURE", Assert.Single(report.diagnostics).code);
            TestModule.captureFailure = false;
            m_runtime.Update(new EditorFrame(0.016f, 6f, isFocused: true));
            Assert.DoesNotContain(sink.reports.Values, static value => value.source.displayName == "Editor State Capture");
        }
        finally
        {
            TestModule.captureFailure = false;
            m_diagnostics.UnregisterSink(sink);
        }
    }

    [Fact]
    public void UnifiedEditorIniPreservesLayoutAndExtensionStateSectionsTogether()
    {
        const string LAYOUT = "[AvaloniaWorkbench]\nLeftWeight=0.2";
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        context.SetPresentationLayout(LAYOUT);
        context.SetLayoutSection("Module.tests", new Dictionary<string, string> { ["openScenes"] = "[\"Scenes/Test.iscene\"]" });
        Assert.True(context.SaveLayoutIfChanged());
        var restored = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        Assert.Equal(LAYOUT, restored.presentationLayout);
        Assert.True(restored.TryGetLayoutSection("Module.tests", out IReadOnlyDictionary<string, string> values));
        Assert.Equal("[\"Scenes/Test.iscene\"]", values["openScenes"]);
        string document = File.ReadAllText(restored.layoutPath);
        Assert.Contains(LAYOUT, document);
        Assert.Contains("[InnoEditor][Module.tests]", document);
        Assert.Contains("openScenes=[\"Scenes/Test.iscene\"]", document);
        Assert.DoesNotContain("Payload=", document);
    }

    [Fact]
    public void StartupRegistryRefreshCannotOverwriteModuleStateBeforeRestore()
    {
        m_runtime.Dispose();
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        context.SetLayoutSection("Module.tests.state", new Dictionary<string, string> { ["value"] = "91" });
        context.SaveLayout();
        TestModule.startCount = 0;
        TestModule.restoredStateValue = 0;
        TestModule.rebuildDuringRestore = true;
        using EditorInteractionRuntime restored = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"))
        );
        restored.Start();
        Assert.Equal(91, TestModule.restoredStateValue);
        TestModule.stateValue = TestModule.restoredStateValue;
        restored.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        restored.SaveState();
        string document = File.ReadAllText(Path.Combine(m_projectRoot, "editor.ini"));
        Assert.Contains("[InnoEditor][Module.tests.state]", document);
        Assert.Contains("value=91", document);
        Assert.False(TestModule.rebuildDuringRestore);
    }

    private EditorInteractionRuntime CreateRuntime(
        EditorContext context,
        params object[] hostServices
    ) => new(context, m_types, m_logs, [m_types, m_identities, m_secondaryIdentities, m_diagnostics, ..hostServices]);

    private TIdentity Register<TIdentity>(TIdentity value)
        where TIdentity : IdentityObject
    {
        Assert.True(m_identities.Register(value));
        return value;
    }
}
