using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Collections;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;

namespace Inno.Editor.Graph.Tests;

public sealed class GraphDocumentControllerTests : IDisposable
{
    private readonly GraphDocumentCodec m_graphCodec = new();

    private readonly string m_testRoot = Path.Combine(
        Path.GetTempPath(),
        "InnoEditorGraphTests",
        Guid.NewGuid().ToString("N")
    );

    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly EditorInteractionRuntime m_runtime;
    private readonly LogRouter m_logs = new();
    private readonly EditorReloadCoordinator m_reloads = new();
    private readonly GraphModuleSink m_sink = new();

    public GraphDocumentControllerTests()
    {
        _ = typeof(GraphEditorModule);
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(GraphDocumentControllerTests).Assembly)
        });
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        m_runtime = new EditorInteractionRuntime(
            new EditorContext(m_testRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_types,
            m_logs,
            [m_serialization, m_sink, m_reloads, new GraphDocumentStore()],
            builtIns: [
                EditorModuleRegistration.Create(static () => new Inno.Editor.Graph.GraphEditorModule()),
                EditorModuleRegistration.Create(static () => new GraphModuleProbe())
            ]
        );
        m_runtime.Start();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_modules.generations.Wait();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (Directory.Exists(m_testRoot))
        {
            Directory.Delete(m_testRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Acceptance", "Lifecycle")]
    public void AssemblyPublicationPreservesNeutralGraphAndRollsBackLaterParticipantFailure(bool reject)
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        Guid id = Guid.NewGuid();
        GraphDocumentController controller = module.OpenDocument(id, new GraphDocument(), m_runtime.interactions.history);
        GraphNodeID nodeID = controller.AddNode("missing.extension.node", new GraphPosition(5, 7));
        controller.MarkSaved();
        controller.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [nodeID] = new(10, 20) });
        byte[] before = m_graphCodec.Encode(controller.document, m_serialization);
        ulong revision = controller.revision;
        var rejection = new RejectionParticipant(reject);
        using IDisposable registration = m_reloads.Register(rejection);
        string directory = Path.Combine(AppContext.BaseDirectory, "Modules");
        for (int iteration = 0; iteration < 10; iteration++)
        {
            using (AssemblyReloadSession reload = m_modules.BeginReload([new DotNetModuleSource
            {
                artifactRootDirectory = Path.Combine(m_testRoot, "Assemblies"),
                moduleName = "GraphRecovery",
                domain = AssemblyDomain.InnoPlugin,
                scope = AssemblyScope.Runtime,
                mainAssemblyPath = Path.Combine(directory, "Inno.Extensibility.Modules.TestModule.dll"),
                preloadAssemblyPaths = [Path.Combine(directory, "Reloadable.PrivateDependency.dll")]
            }])) {
                if (reject)
                {
                    Assert.Throws<InvalidOperationException>(() => m_reloads.Execute(reload));
                }
                else
                {
                    _ = m_reloads.Execute(reload);
                }
            }
            m_modules.generations.Wait();
            Assert.Equal(GenerationState.Ready, m_modules.generations.state);
            Assert.Equal(before, m_graphCodec.Encode(controller.document, m_serialization));
        }
        m_modules.generations.Wait();
        Assert.Equal(before, m_graphCodec.Encode(controller.document, m_serialization));
        Assert.Equal(revision, controller.revision);
        Assert.True(controller.isDirty);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.False(controller.isDirty);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(controller.isDirty);
        Assert.Equal(GenerationState.Ready, m_modules.generations.state);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Empty(controller.document.nodes);
        Assert.True(controller.isDirty);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Single(controller.document.nodes);
        Assert.False(controller.isDirty);
    }

    [Fact]
    public void CleanRebindReplacesSavedContentAndDirtyRebindPreservesIt()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        IEditorHistory history = m_runtime.interactions.history;
        Guid id = Guid.NewGuid();
        GraphDocumentController controller = module.OpenDocument(id, new GraphDocument(), history);
        var replacement = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("rebound"), "tests.node");
        replacement.AddNode(node);

        module.RebindDocument(id, replacement);
        Assert.False(controller.isDirty);
        controller.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [node.id] = new(10, 20) });
        module.RebindDocument(id, new GraphDocument());
        Assert.True(controller.isDirty);
        Assert.Equal(new GraphPosition(10, 20), controller.document.FindNode(node.id)!.position);

        Assert.True(history.Undo().succeeded);
        Assert.False(controller.isDirty);
        Assert.Equal(default, controller.document.FindNode(node.id)!.position);
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    public void ReopenedDocumentsReleasePayloadsAndRejectRetiredControllers()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        Guid identity = Guid.NewGuid();
        List<(GraphDocumentController controller, WeakReference<GraphDocument> document)> retired = [];
        for (int iteration = 0; iteration < 2; iteration++)
        {
            retired.Add(OpenAndClose());
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        foreach ((GraphDocumentController controller, WeakReference<GraphDocument> document) entry in retired)
        {
            Assert.False(entry.controller.isAvailable);
            Assert.False(entry.document.TryGetTarget(out _));
            Assert.Throws<InvalidOperationException>(() => entry.controller.AddNode("retired", default));
        }
        Assert.False(module.TryOpenDocument(identity, m_runtime.interactions.history, out _));

        [MethodImpl(MethodImplOptions.NoInlining)]
        (GraphDocumentController, WeakReference<GraphDocument>) OpenAndClose()
        {
            var document = new GraphDocument();
            GraphDocumentController controller = module.OpenDocument(identity, document, m_runtime.interactions.history);
            controller.AddNode("missing.example", new GraphPosition(7f, 9f));
            Assert.True(module.CloseDocument(identity));
            return (controller, new WeakReference<GraphDocument>(document));
        }
    }

    [Fact]
    public void MissingGraphHistoryRecoversWithoutLosingDirtyStateOrReusingStaleController()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        IEditorHistory history = m_runtime.interactions.history;
        Guid id = Guid.NewGuid();
        GraphDocumentController controller = module.OpenDocument(id, new GraphDocument(), history);
        controller.AddNode("temporarily.missing.node", default);
        string? undoName = history.undoName;
        module.SetAvailability(id, false);
        Assert.False(history.canUndo);
        _ = history.Undo();
        Assert.Equal(undoName, history.undoName);
        Assert.Single(controller.document.nodes);
        module.SetAvailability(id, true);
        Assert.True(history.canUndo);
        _ = history.Undo();
        Assert.Empty(controller.document.nodes);
        _ = history.Redo();
        Assert.Single(controller.document.nodes);
        module.RebindDocument(id, new GraphDocument());
        Assert.Single(controller.document.nodes);
        Assert.True(controller.isDirty);
        Assert.True(module.TryOpenDocument(id, history, out GraphDocumentController? joined));
        Assert.Same(controller.document, joined!.document);
        Assert.True(module.CloseDocument(id));
        Assert.False(controller.isAvailable);
        _ = module.OpenDocument(id, new GraphDocument(), history);
        Assert.Throws<InvalidOperationException>(() => controller.AddNode("stale", default));
    }

    [Fact]
    public void AddNodeRecordsNeutralHistoryPayload()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        var history = new RecordingHistory();
        var document = new GraphDocument();
        GraphDocumentController controller = module.OpenDocument(Guid.NewGuid(), document, history);

        GraphNodeID nodeID = controller.AddNode("test.node", new GraphPosition(2f, 3f));
        EditorHistoryChange change = Assert.Single(history.changes);

        Assert.Equal(nodeID, Assert.Single(document.nodes).id);
        Assert.True(change.payload.length > 0);
        change.Dispose();
    }

    [Fact]
    public void ReplaceDocumentIsAtomicUndoableAndDoesNotRetainTheCallerDocument()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        var history = new RecordingHistory();
        var document = new GraphDocument();
        document.AddNode(new GraphNodeRecord(new GraphNodeID("old"), "test.old"));
        GraphDocumentController controller = module.OpenDocument(Guid.NewGuid(), document, history);
        var replacement = new GraphDocument();
        var replacementNode = new GraphNodeRecord(new GraphNodeID("new"), "test.new");
        replacement.AddNode(replacementNode);

        controller.ReplaceDocument(replacement, "Replace Test Graph");
        replacementNode.position = new GraphPosition(99f, 99f);

        GraphNodeRecord current = Assert.Single(controller.document.nodes);
        Assert.Equal(new GraphNodeID("new"), current.id);
        Assert.Equal(default, current.position);
        Assert.Equal(1UL, controller.revision);
        Assert.True(controller.isDirty);
        Assert.Single(history.changes).Dispose();
        history.changes.Clear();
    }

    [Fact]
    public void CopyPasteRemapsNodesAndPreservesInternalConnections()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        var history = new RecordingHistory();
        var document = new GraphDocument();
        GraphDocumentController controller = module.OpenDocument(Guid.NewGuid(), document, history);
        GraphNodeID first = controller.AddNode("test.first", new GraphPosition(1f, 2f));
        GraphNodeID second = controller.AddNode("test.second", new GraphPosition(3f, 4f));
        controller.Connect(
            new GraphEndpoint(first, new GraphPortID("out")),
            new GraphEndpoint(second, new GraphPortID("in"))
        );

        GraphClipboardData clipboard = controller.Copy([first, second]);
        IReadOnlyList<GraphNodeID> pasted = controller.Paste(clipboard, new GraphPosition(10f, 20f));

        Assert.Equal(2, pasted.Count);
        Assert.DoesNotContain(first, pasted);
        Assert.DoesNotContain(second, pasted);
        Assert.Equal(4, document.nodes.Count);
        Assert.Equal(2, document.edges.Count);
        GraphNodeRecord pastedFirst = document.FindNode(pasted[0])!;
        Assert.Equal(new GraphPosition(11f, 22f), pastedFirst.position);
        history.DisposeChanges();
    }

    [Fact]
    public void CanvasZoomPreservesGraphPointUnderPivot()
    {
        var canvas = new GraphCanvasState();
        canvas.SetViewport(new GraphPosition(10f, 20f), 1f);

        canvas.ZoomAt(2f, 110f, 220f);

        Assert.Equal(2f, canvas.zoom);
        Assert.Equal(new GraphPosition(-90f, -180f), canvas.pan);
    }

    [Fact]
    public void SeparateDragsOfTheSameSelectionUndoIndependentlyAfterAutosave()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        IEditorHistory history = m_runtime.interactions.history;
        GraphDocumentController controller = module.OpenDocument(Guid.NewGuid(), new GraphDocument(), history);
        GraphNodeID node = controller.AddNode("test.node", default);
        controller.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [node] = new(10, 20) });
        controller.MarkSaved();
        controller.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [node] = new(30, 40) });
        controller.MarkSaved();
        Assert.True(history.Undo().succeeded);
        Assert.Equal(new GraphPosition(10, 20), controller.document.FindNode(node)!.position);
        Assert.True(controller.isDirty);
        controller.MarkSaved();
        Assert.True(history.Undo().succeeded);
        Assert.Equal(default, controller.document.FindNode(node)!.position);
        Assert.True(controller.isDirty);
        Assert.True(history.Redo().succeeded);
        Assert.Equal(new GraphPosition(10, 20), controller.document.FindNode(node)!.position);
        Assert.False(controller.isDirty);
    }

    [Fact]
    public void PasteRemapRunsInsideTheSameAtomicHistoryOperation()
    {
        GraphEditorModule module = Assert.IsType<GraphEditorModule>(m_sink.module);
        IEditorHistory history = m_runtime.interactions.history;
        GraphDocumentController controller = module.OpenDocument(Guid.NewGuid(), new GraphDocument(), history);
        GraphNodeID owner = controller.AddNode("test.owner", default);
        GraphNodeID child = controller.AddNode("test.child", default);
        GraphClipboardData copy = controller.Copy([owner, child]);
        IReadOnlyList<GraphNodeID> created = controller.Paste(copy, new GraphPosition(10, 10), (
            node,
            remap
        ) =>
            node.SetValue("owner", new GraphSerializedValue(Encoding.UTF8.GetBytes(remap[owner].value))));
        Assert.Equal(
            created[0].value,
            Encoding.UTF8.GetString(controller.document.FindNode(created[1])!.values["owner"].data.Span)
        );
        Assert.True(history.Undo().succeeded);
        Assert.Equal(2, controller.document.nodes.Count);
        byte[] before = m_graphCodec.Encode(controller.document, m_serialization);
        Assert.Throws<InvalidOperationException>(() => controller.Paste(copy, default, (
            node,
            remap
        ) => throw new InvalidOperationException("Rejected node remapping")));
        Assert.Equal(before, m_graphCodec.Encode(controller.document, m_serialization));
    }

    private sealed class RejectionParticipant(bool reject) : IEditorReloadParticipant, IGenerationChange
    {
        public IGenerationChange Capture(AssemblyReloadContext context) => this;

        public void RefreshDiagnostics() {}

        public void PrepareForActivation() {}

        public void Apply()
        {
            if (reject) throw new InvalidOperationException("Later recovery participant rejected the candidate.");
        }

        public void Complete() {}

        public void RollbackStructure() {}

        public void RestorePreviousState() {}
    }

    private sealed class RecordingHistory : IEditorHistory
    {
        public List<EditorHistoryChange> changes { get; } = [];
        public bool canRecordIndependentChange => true;
        public bool canUndo => false;
        public bool canRedo => false;
        public bool isFaulted => false;
        public string? undoName => null;
        public string? redoName => null;
        public string? undoUnavailableReason => null;
        public string? redoUnavailableReason => null;
        public string? faultReason => null;
        public long residentBytes => 0;
        public long diskBytes => 0;

        public EditorHistoryTransaction BeginTransaction(string name) => throw new NotSupportedException();

        public EditorHistoryResult Execute(
            string name,
            EditorHistoryChange change
        ) => throw new NotSupportedException();

        public void RecordApplied(
            string name,
            EditorHistoryChange change
        ) {
            _ = name;
            changes.Add(change);
        }

        public EditorHistoryResult Undo() => throw new NotSupportedException();

        public EditorHistoryResult Redo() => throw new NotSupportedException();

        public IDisposable ReserveIndependentChange() => throw new NotSupportedException();

        public System.Threading.Tasks.ValueTask<EditorHistoryResult> UndoAsync() => throw new NotSupportedException();

        public System.Threading.Tasks.ValueTask<EditorHistoryResult> RedoAsync() => throw new NotSupportedException();

        public void DisposeChanges()
        {
            foreach (EditorHistoryChange change in changes)
            {
                change.Dispose();
            }

            changes.Clear();
        }
    }

    private sealed class GraphModuleSink
    {
        internal GraphEditorModule? module { get; set; }
    }

    [EditorModule("tests.graph.module-probe")]
    private sealed class GraphModuleProbe : EditorModule
    {
        private GraphEditorModule m_graphs = default!;
        private GraphModuleSink m_sink = default!;

        protected override void OnStart(EditorContext context)
        {
            GraphEditorModule graphs = context.modules.Get<GraphEditorModule>();
            GraphModuleSink sink = context.services.Get<GraphModuleSink>();
            m_graphs = graphs;
            m_sink = sink;
            _ = context;
            m_sink.module = m_graphs;
        }
    }
}
