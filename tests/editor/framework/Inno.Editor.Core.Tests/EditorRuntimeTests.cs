using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Jobs;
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
    private readonly EditorRuntimeProbe m_probe = new();
    private readonly EditorActionProbe m_actions = new();
    private readonly EditorInteractionRuntime m_runtime;

    public EditorRuntimeTests()
    {
        Directory.CreateDirectory(Path.Combine(m_projectRoot, "Assets"));
        m_diagnosticScope = m_diagnostics.EnterScope();
        m_modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorRuntimeTests).Assembly) }
        );
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_probe
        );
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
        Assert.Throws<InvalidOperationException>(() => m_runtime.interactions.TryGetModule<EditorModule>(out _));
        Assert.True(m_runtime.interactions.TryGetModule<TestModule>(out TestModule? first));
        Assert.NotNull(first);
        Assert.True(m_runtime.interactions.TryGetModule<TestModule>(out TestModule? again));
        Assert.Same(first, again);
        m_probe.throwWhenRead = true;
        m_runtime.Update(new EditorFrame());
        Assert.False(m_runtime.interactions.TryGetModule<UpdateBarrierModule>(out UpdateBarrierModule? quarantined));
        Assert.Null(quarantined);
        Assert.False(m_runtime.context.modules.TryGet<UpdateBarrierModule>(out _));
    }

    [Fact]
    public void DiscoveredModulesReplaceInstancesWhenStartupRequestsAnotherGeneration()
    {
        TestModule original = m_runtime.context.modules.Get<TestModule>();
        m_probe.rebuildDuringStart = true;
        m_types.Rebuild();
        Assert.NotSame(original, m_runtime.context.modules.Get<TestModule>());
        Assert.Equal(3, m_probe.startCount);
        Assert.Equal(2, m_probe.stopCount);
    }

    [Fact]
    public void ModuleProjectionSurvivesRetirementWithObservedEdges()
    {
        System.Collections.Generic.IReadOnlyList<EditorModuleInfo> rows = m_runtime.interactions.DescribeModules();
        m_runtime.Dispose();
        EditorModuleInfo dependent = rows.Single(row => row.name == nameof(ChainDependentModule));
        EditorModuleInfo dependency = rows.Single(row => row.name == nameof(ChainDependencyModule));
        Assert.Contains(dependency.id, dependent.dependencies);
        Assert.True(dependency.position < dependent.position);
        Assert.Contains(rows, row => !row.isModule && row.name == nameof(TypeCatalog));
    }

    [Fact]
    public void ModuleRequestedDuringStartStartsBeforeAndStopsAfterItsDependent()
    {
        m_runtime.Dispose();

        string[] chain = m_probe.events.Where(static value => value.StartsWith("chain-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "chain-b.start", "chain-a.start", "chain-a.stop", "chain-b.stop" }, chain);
    }

    [Fact]
    public void ModuleStartupCycleReportsTheCompleteChain()
    {
        var probe = new EditorRuntimeProbe { startCycle = true };
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            probe
        );

        Exception? failure = Record.Exception(runtime.Start);

        Assert.NotNull(failure);
        Assert.Contains("tests.chain-a -> tests.cycle-b -> tests.chain-a", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ModuleContextResolvesStartedDependenciesDuringStartupAndShutdown()
    {
        IEditorModules modules = m_runtime.context.modules;
        AStopObserverModule consumer = modules.Get<AStopObserverModule>();
        Assert.Same(modules.Get<TestModule>(), consumer.startedDependency);
        Assert.False(consumer.foundSelfDuringStart);
        Assert.False(modules.TryGet<IEditorModules>(out _));
        m_runtime.Dispose();
        Assert.True(consumer.foundDependencyDuringStop);
        Assert.True(consumer.foundSelfDuringStop);
        Assert.False(modules.TryGet<TestModule>(out _));
    }

    [Fact]
    public void ModulesReleaseTheirOwnObserversAfterStartupAndFailure()
    {
        EditorContext context = m_runtime.context;
        int hostCalls = 0;
        context.moduleStopped += _ => hostCalls++;
        using var original = new StopObserver();
        using var replacement = new StopObserver();
        using var failed = new StopObserver { fail = true };
        original.Start(context);
        Assert.Throws<InvalidOperationException>(() => failed.Start(context));
        replacement.Start(context);
        original.Stop(context);
        failed.Stop(context);
        replacement.Stop(context);
        Assert.Equal(3, hostCalls);
        Assert.Equal(0, failed.calls);
        Assert.Equal(0, original.calls);
        Assert.Equal(2, replacement.calls);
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
    public void InteractionRuntimeRejectsExtensionWhenHostServiceIsUnavailable()
    {
        var probe = new EditorRuntimeProbe();
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            probe
        );
        runtime.Start();
        Assert.DoesNotContain(runtime.panels, static panel => panel.id == "tests.host-service");
        Assert.Null(probe.hostService);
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
        Assert.Equal(0, m_actions.historyValue);
    }

    [Fact]
    public void RuntimeDiscoversModulesAndPanelsWithoutRegistrationCalls()
    {
        Assert.True(m_probe.startCount > 0);
        Assert.True(m_probe.attachCount > 0);
        Assert.False(m_probe.firstAttachPrecededModuleStart);
        Assert.True(m_runtime.panelCount >= 1);
    }

    [Fact]
    public void BlockingModuleDefersOnlyModulesOrderedAfterIt()
    {
        m_probe.block = true;
        m_runtime.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        Assert.Equal(0, m_probe.updateCount);
        m_probe.block = false;
        m_runtime.Update(new EditorFrame(0.016f, 0.032f, isFocused: true));
        Assert.Equal(1, m_probe.updateCount);
    }

    [Fact]
    public void ThrowingModuleBarrierIsQuarantinedWithoutStoppingFollowingModules()
    {
        m_probe.throwWhenRead = true;
        m_runtime.Update(new EditorFrame(0.016f, 0.016f, isFocused: true));
        m_runtime.Update(new EditorFrame(0.016f, 0.032f, isFocused: true));
        Assert.Equal(1, m_probe.barrierReadCount);
        Assert.Equal(2, m_probe.updateCount);
    }

    [Fact]
    public void QueuedActionExecutesAtRuntimeSafePoint()
    {
        m_runtime.interactions.For("tests/other").Enqueue("tests.deferred");
        Assert.Equal(0, m_actions.deferredCount);
        m_runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(1, m_actions.deferredCount);
    }

    [Fact]
    public void BuiltInUndoAndRedoActionsExposeHistoryThroughMenusAndShortcuts()
    {
        m_actions.historyValue = 1;
        m_runtime.interactions.history.RecordApplied("Change Test Value", NeutralHistoryHandler.CreateChange(before: 0, after: 1));
        EditorInteraction global = m_runtime.interactions.For("editor/global");
        EditorActionAvailability undo = global.Query("editor/undo");
        Assert.True(undo.canExecute);
        Assert.Equal("Undo Change Test Value", global.Describe("editor/undo").displayName);
        Assert.True(global.Execute("editor/undo").accepted);
        Assert.Equal(0, m_actions.historyValue);
        EditorActionAvailability redo = global.Query("editor/redo");
        Assert.True(redo.canExecute);
        Assert.Equal("Redo Change Test Value", global.Describe("editor/redo").displayName);
        Assert.True(global.Execute("editor/redo").accepted);
        Assert.Equal(1, m_actions.historyValue);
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
        m_actions.historyValue = 32;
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
        Assert.Equal(9, m_actions.historyValue);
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
        m_actions.isChecked = true;
        EditorToolbarItem active = Assert.Single(interaction.BuildToolbar().items);
        Assert.Equal(EditorToolbarIcon.Stop, active.icon);
        Assert.Equal("Stop Runtime", active.tooltip);
        Assert.True(active.presentation.isChecked);
        interaction.Enqueue(active.actionID);
        m_runtime.Update(new EditorFrame(0.016f, 1f, isFocused: true));
        Assert.Equal(1, m_actions.toolbarCount);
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
        m_probe.throwFromWindowPadding = true;
        EditorPanelExtension panel = Assert.Single(m_runtime.panels.Where(static value => value.id == "tests.panel"));
        Assert.False(panel.TryGetWindowPresentation(out _, out _, out _));
        Assert.False(panel.isOpen);
    }

    [Fact]
    public void ShutdownDetachesPanelsBeforeStoppingModulesThenDisposesInteractionsAndExtensions()
    {
        IEditorHistory history = m_runtime.interactions.history;
        m_probe.failLateStop = true;
        AggregateException failure = Assert.Throws<AggregateException>(m_runtime.Dispose);
        Assert.Contains("Injected module stop failure", failure.ToString());
        Assert.Equal(GenerationState.Faulted, m_modules.generations.state);
        Assert.Throws<InvalidOperationException>(() => m_modules.generations.EnsureReady("reload after failed extension retirement"));
        Assert.True(m_probe.historyAvailableDuringStop);
        Assert.Throws<ObjectDisposedException>(() => history.BeginTransaction("Disposed probe"));
        Assert.True(m_probe.events.IndexOf("panel.detach") < m_probe.events.IndexOf("module.stop"));
        Assert.Equal(1, m_probe.observerStops);
        Assert.Equal(1, m_probe.throwingStops);
    }

    [Fact]
    public void FailedModuleStartIsStoppedBeforeCandidateDisposal()
    {
        m_runtime.Dispose();
        int stops = m_probe.stopCount;
        m_probe.throwOnStart = true;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_probe
        );
        try
        {
            Assert.Throws<InvalidOperationException>(runtime.Start);
            Assert.Equal(stops + 1, m_probe.stopCount);
            Assert.Equal(GenerationState.Ready, m_modules.generations.state);
        }
        finally
        {
            m_probe.throwOnStart = false;
        }
    }

    [Fact]
    public void FailedPanelAttachmentIsCompensatedBeforeItIsQuarantined()
    {
        m_runtime.Dispose();
        int detaches = m_probe.detachCount;
        m_probe.throwOnAttach = true;
        using EditorInteractionRuntime runtime = CreateRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_probe
        );
        try
        {
            runtime.Start();
            Assert.Equal(detaches + 1, m_probe.detachCount);
            Assert.DoesNotContain(runtime.panels, static panel => panel.id == "tests.panel");
            Assert.Equal(GenerationState.Ready, m_modules.generations.state);
            runtime.Dispose();
            Assert.Equal(detaches + 1, m_probe.detachCount);
        }
        finally
        {
            m_probe.throwOnAttach = false;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LifecycleFailureIsReportedAfterAllCompletedStagesAndFaultsAdmission(bool panelFailure)
    {
        m_probe.throwOnStop = !panelFailure;
        m_probe.throwOnDetach = panelFailure;
        try
        {
            AggregateException failure = Assert.Throws<AggregateException>(m_runtime.Dispose);
            Assert.Contains(panelFailure ? "Injected panel detach failure" : "Injected module stop failure", failure.ToString());
            Assert.Equal(1, m_probe.stopCount);
            Assert.Equal(1, m_probe.detachCount);
            Assert.Equal(1, m_probe.observerStops);
            Assert.Equal(GenerationState.Faulted, m_modules.generations.state);
            m_runtime.Dispose();
            Assert.Equal(1, m_probe.stopCount);
        }
        finally
        {
            m_probe.throwOnStop = false;
            m_probe.throwOnDetach = false;
        }
    }

    [Fact]
    public void PendingPanelAndModuleDrainBeforeHistoryAndExtensionResourcesAreDisposed()
    {
        IEditorHistory history = m_runtime.interactions.history;
        m_probe.pendingDetaches = 2;
        m_probe.pendingStops = 2;
        m_runtime.Dispose();
        Assert.Equal(3, m_probe.detachCount);
        Assert.Equal(3, m_probe.stopCount);
        Assert.True(m_probe.historyAvailableDuringStop);
        Assert.Throws<ObjectDisposedException>(() => history.BeginTransaction("Disposed probe"));
        Assert.Equal(1, m_probe.observerStops);
        Assert.Equal(GenerationState.Ready, m_modules.generations.state);
        Assert.Equal(
            new[] { "panel.detach", "panel.detach", "panel.detach", "module.stop", "module.stop", "module.stop" },
            m_probe.events.Where(static value => value is "panel.detach" or "module.stop")
        );
    }

    [Fact]
    public void ModuleStateAndPanelVisibilityRestoreForTheSameProject()
    {
        m_probe.stateValue = 42;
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
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_probe
        );
        restored.Start();
        Assert.Equal(42, m_probe.restoredStateValue);
        Assert.True(Assert.Single(restored.panels.Where(static value => value.id == "tests.panel")).isOpen);
    }

    [Fact]
    public void MalformedModuleStateValueUsesTheExtensionFallback()
    {
        m_runtime.Dispose();
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        context.SetLayoutSection("Module.tests.state", new Dictionary<string, string> { ["value"] = "not-json" });
        context.SaveLayout();
        m_probe.restoredStateValue = -1;
        using EditorInteractionRuntime restored = CreateRuntime(context, m_probe);
        restored.Start();
        Assert.Equal(0, m_probe.restoredStateValue);
    }

    [Fact]
    public void ExtensionStateCaptureFailurePublishesCurrentDiagnosticUntilRetrySucceeds()
    {
        var sink = new TestDiagnosticSink();
        m_diagnostics.RegisterSink(sink);
        try
        {
            m_probe.captureFailure = true;
            m_runtime.Update(new EditorFrame(0.016f, 3f, isFocused: true));
            DiagnosticReport report = Assert.Single(
                sink.reports.Values.Where(static value => value.source.displayName == "Editor State Capture")
            );
            Assert.Equal("EDITOR-STATE-CAPTURE", Assert.Single(report.diagnostics).code);
            m_probe.captureFailure = false;
            m_runtime.Update(new EditorFrame(0.016f, 6f, isFocused: true));
            Assert.DoesNotContain(sink.reports.Values, static value => value.source.displayName == "Editor State Capture");
        }
        finally
        {
            m_probe.captureFailure = false;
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
    public void StopDoesNotWaitForUserJobsOrRepeatAfterTheyFinish()
    {
        EditorContext context = m_runtime.context;
        using var module = new WorkingModule();
        module.Start(context);
        module.Update(context);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => module.running.Task.IsCompleted, TimeSpan.FromSeconds(5)));
            module.Stop(context);
            Assert.False(module.work!.IsCompleted);
            Assert.Equal(1, module.stops);
        }
        finally
        {
            module.release.TrySetResult();
        }
        Assert.True(SpinWait.SpinUntil(() => module.work!.IsCompleted, TimeSpan.FromSeconds(5)));
        module.Stop(context);
        Assert.Equal(1, module.stops);
        Assert.Equal(0, module.notifications);
    }

    private EditorInteractionRuntime CreateRuntime(
        EditorContext context,
        EditorRuntimeProbe? probe = null,
        params object[] hostServices
    ) => new(
        context,
        m_types,
        m_logs,
        [m_types, m_identities, m_secondaryIdentities, m_diagnostics, m_actions, probe ?? new EditorRuntimeProbe(), .. hostServices],
        moduleIDs: [
            "tests.stop-observer",
            "tests.chain-b",
            "tests.chain-a",
            "tests.cycle-b",
            "tests.following-update",
            "tests.state",
            "tests.update-barrier",
            "tests.throwing-stop"
        ]
    );

    private TIdentity Register<TIdentity>(TIdentity value)
        where TIdentity : IdentityObject
    {
        Assert.True(m_identities.Register(value));
        return value;
    }

    private sealed class WorkingModule : EditorModule
    {
        internal readonly TaskCompletionSource running = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int stops;
        internal int notifications;
        internal Task? work;

        protected override void OnUpdate(EditorContext context)
        {
            context.moduleStopped += Observe;
            work = JobResourceManager.instance.RunIOAsync(async () =>
            {
                running.SetResult();
                await release.Task.ConfigureAwait(false);
            });
        }

        protected override void OnStop(EditorContext context)
        {
            context.moduleStopped -= Observe;
            stops++;
        }

        private void Observe(EditorModule module) => notifications++;
    }

    private sealed class StopObserver : EditorModule
    {
        internal bool fail;
        internal int calls;

        protected override void OnStart(EditorContext context)
        {
            context.moduleStopped += Observe;
            if (fail)
            {
                context.moduleStopped -= Observe;
                throw new InvalidOperationException();
            }
        }

        protected override void OnStop(EditorContext context) => context.moduleStopped -= Observe;

        private void Observe(EditorModule module) => calls++;
    }
}
