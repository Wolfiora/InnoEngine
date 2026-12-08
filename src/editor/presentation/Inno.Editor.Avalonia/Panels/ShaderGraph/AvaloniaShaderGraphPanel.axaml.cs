using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel : UserControl
{
    private readonly EditorInteractions m_interactions;
    private readonly Action<Action> m_enqueue;
    private EditorDocumentContext[] m_documents = [];
    private Guid m_document;
    private GraphNodeID[]? m_newSelection;
    private GraphNodeID? m_nodeToReveal;
    private ShaderGraphSnapshot? m_snapshot;
    private ShaderGraphInspection? m_inspection;
    private GraphClipboard? m_clipboard;
    private bool m_updatingDocuments;
    private bool m_refresh = true;
    private long m_assetRevision = -1;
    private long m_typeVersion = -1;
    private long m_restoreRevision = -1;
    private string? m_restoreError;

    internal AvaloniaShaderGraphPanel(
        EditorInteractions interactions,
        AvaloniaPresentationContext presentation,
        Action<Action> enqueue
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        InitializeComponent();
        m_nodeTypeFlyout = NodeTypes.Flyout as Flyout ?? throw new InvalidOperationException("Missing node type picker Flyout.");
        ConfigureNodeTypePicker();
        m_preview = new AvaloniaViewport(interactions, presentation, $"shader-graph-preview/{m_checkOwner:N}") { Height = 150 };
        m_previewReporter = m_previewDiagnostics.CreateReporter(new DiagnosticSource("shader-graph-preview", "Shader Graph Preview"));
        PreviewSurface.Content = m_preview;
        SaveGraph.Click += (
            _,
            _
        ) => QueueTargetAction(ShaderActionIDs.C_SAVE);
        ReloadGraph.Click += (
            _,
            _
        ) => QueueTargetAction(ShaderActionIDs.C_RELOAD);
        CheckGraph.Click += (
            _,
            _
        ) => BeginCheck();
        AddNode.Click += (
            _,
            _
        ) => QueueNode();
        OutputStage.ItemsSource = new[] { ShaderStage.Vertex, ShaderStage.Fragment, ShaderStage.Compute };
        AddOutput.Click += (
            _,
            _
        ) => QueueOutput();
        FrameGraph.Click += (
            _,
            _
        ) => Canvas.FrameAll();
        FormatGraph.Click += (
            _,
            _
        ) => QueueSelectionAction(ShaderActionIDs.C_FORMAT);
        GroupNodes.Click += (
            _,
            _
        ) => QueueSelectionAction(ShaderActionIDs.C_GROUP);
        UngroupNodes.Click += (
            _,
            _
        ) => QueueSelectionAction(ShaderActionIDs.C_UNGROUP);
        Documents.SelectionChanged += (
            _,
            _
        ) => ChangeDocument();
        Canvas.KeyDown += OnCanvasKeyDown;
        Canvas.nodesMoved += MoveNodes;
        Canvas.portsConnected += ConnectPorts;
        Canvas.selectionChanged += SelectNodes;
        m_interactions.events.dispatched += OnEditorEvent;
    }

    internal Guid activeAssetID { get; private set; }

    internal void Retire()
    {
        m_interactions.events.dispatched -= OnEditorEvent;
        m_nodeTypeFlyout.Hide();
        ClearCheck();
        m_previewReporter.Dispose();
    }

    internal void Open(Guid document)
    {
        if (m_document != document)
        {
            ClearCheck();
            m_restoreError = null;
            m_document = document;
            m_snapshot = null;
            m_inspection = null;
            m_newSelection = null;
            m_nodeToReveal = null;
            Canvas.ResetView();
            RefreshInspector();
            m_refresh = true;
        }
    }

    internal void Advance(Guid restoreAssetID)
    {
        if (m_document == Guid.Empty && restoreAssetID != Guid.Empty)
        {
            TryRestoreDocument(restoreAssetID);
        }
        UpdateDocuments();
        if (!TryResolve(m_document, out ShaderDocuments documents, out ShaderDocument source, out _, out long assetRevision)
            || !m_interactions.TryGetModule(out ShaderGraphDefinitions? definitions) || definitions is null
        ) {
            if (m_snapshot is not null)
            {
                Canvas.Present([], [], []);
                m_snapshot = null;
                m_inspection = null;
                RefreshInspector();
            }
            Canvas.canEdit = false;
            SaveGraph.IsEnabled = false;
            ReloadGraph.IsEnabled = false;
            NodeTypes.IsEnabled = false;
            AddNode.IsEnabled = false;
            AddOutput.IsEnabled = false;
            FormatGraph.IsEnabled = false;
            GroupNodes.IsEnabled = false;
            UngroupNodes.IsEnabled = false;
            AdvanceCheck();
            m_refresh = true;
            string emptyStatus = m_document == Guid.Empty && restoreAssetID == Guid.Empty
                                 ? "Open a Shader asset from File."
                                 : "Shader source is unavailable.";
            GraphStatus.Text = m_restoreError ?? emptyStatus;
            return;
        }
        if (m_refresh || m_assetRevision != assetRevision || m_typeVersion != definitions.typeVersion)
        {
            RefreshGraph(documents, source, definitions);
            m_assetRevision = assetRevision;
            m_typeVersion = definitions.typeVersion;
            m_refresh = false;
        }
        Canvas.canEdit = !source.readOnly && m_snapshot?.isAvailable == true;
        SaveGraph.IsEnabled = Canvas.canEdit;
        ReloadGraph.IsEnabled = m_snapshot?.isAvailable == true;
        NodeTypes.IsEnabled = m_snapshot?.isAvailable == true && m_nodeTypes.Length != 0;
        AddNode.IsEnabled = Canvas.canEdit && m_selectedNodeType is not null;
        AddOutput.IsEnabled = Canvas.canEdit && OutputStage.SelectedItem is ShaderStage;
        FormatGraph.IsEnabled = Canvas.canEdit;
        GroupNodes.IsEnabled = Canvas.canEdit && Canvas.selectedNodes.Count > 0;
        UngroupNodes.IsEnabled = GroupNodes.IsEnabled;
        AdvanceCheck(source.id);
        AdvancePreview();
    }

    private void TryRestoreDocument(Guid assetID)
    {
        if (!m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !m_interactions.TryGetModule(out ShaderDocuments? documents) || documents is null
            || m_restoreRevision == assets.pipeline.revision
        ) {
            return;
        }

        AssetPipeline pipeline = assets.pipeline;
        m_restoreRevision = pipeline.revision;
        if (!pipeline.TryGetInfo(assetID, out AssetInfo? info) || info is null
            || info.status is AssetImportStatus.Missing or AssetImportStatus.Conflict
            || !pipeline.TryGetFileSystemEntry(info.assetPath, out AssetFileEntry entry)
            || !pipeline.TryGetAssetType(info.assetPath, out Type? assetType) || assetType != typeof(ShaderAsset)
        ) {
            return;
        }

        try
        {
            if (documents.TryOpen(entry, out ShaderDocument source))
            {
                Open(source.documentID);
            }
        }
        catch (Exception failure) when ((failure is IOException
                                         or UnauthorizedAccessException
                                         or InvalidOperationException
                                         or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            m_restoreError = "Could not restore the Shader: " + failure.Message;
        }
    }

    private bool TryResolve(
        Guid document,
        out ShaderDocuments documents,
        out ShaderDocument source,
        out AssetFileEntry entry,
        out long assetRevision
    ) {
        documents = null!;
        source = null!;
        entry = null!;
        assetRevision = -1;
        EditorDocumentContext? context = m_documents.FirstOrDefault(candidate => candidate.documentID == document);
        if (context?.isProviderAvailable != true
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !m_interactions.TryGetModule(out ShaderDocuments? current) || current is null
            || !assets.pipeline.TryGetFileSystemEntry(AssetPath.Parse(context.assetPath), out entry)
            || !current.TryGet(entry, out source)
        ) {
            return false;
        }
        documents = current;
        assetRevision = assets.pipeline.revision;
        return true;
    }

    private void UpdateDocuments()
    {
        EditorDocumentContext[] documents = m_interactions.documents.documents
            .Where(static document => document.providerID == "inno.shader.graph")
            .ToArray();
        int selected = Array.FindIndex(documents, document => document.documentID == m_document);
        activeAssetID = selected >= 0 ? documents[selected].assetID : Guid.Empty;
        if (m_documents.SequenceEqual(documents) && Documents.SelectedIndex == selected)
        {
            return;
        }
        m_updatingDocuments = true;
        try
        {
            m_documents = documents;
            Documents.ItemsSource = documents.Select(static document => document.title).ToArray();
            Documents.SelectedIndex = selected;
        }
        finally
        {
            m_updatingDocuments = false;
        }
    }

    private void ChangeDocument()
    {
        if (!m_updatingDocuments && Documents.SelectedIndex >= 0)
        {
            Open(m_documents[Documents.SelectedIndex].documentID);
        }
    }

    private void RefreshGraph(
        ShaderDocuments documents,
        ShaderDocument source,
        ShaderGraphDefinitions definitions
    ) {
        ShaderGraphSnapshot snapshot = documents.Read(source);
        ShaderGraphInspection inspection = documents.Inspect(source);
        AvaloniaGraphCanvas.Node[] nodes = snapshot.document.nodes.Select(node =>
        {
            IReadOnlyList<ShaderNodePort> ports = inspection.ports.GetValueOrDefault(node.id) ?? [];
            return new AvaloniaGraphCanvas.Node(
                node,
                NodeTitle(node.definitionID),
                ports.Select(port => new AvaloniaGraphCanvas.Port(
                    new GraphEndpoint(node.id, new GraphPortID(port.id)),
                    port.direction,
                    port.id + "  " + port.type.id
                )).ToArray()
            );
        }).ToArray();
        AvaloniaGraphCanvas.Group[] groups = documents.ReadGroups(snapshot.document)
            .Select(static group => new AvaloniaGraphCanvas.Group(
                group.title,
                group.nodes.Select(static node => new GraphNodeID(node)).ToHashSet()
            ))
            .ToArray();
        Canvas.canEdit = !source.readOnly && snapshot.isAvailable;
        Canvas.Present(nodes, snapshot.document.edges, groups);
        m_snapshot = snapshot;
        m_inspection = inspection;
        if (m_nodeToReveal is { } nodeToReveal)
        {
            m_nodeToReveal = null;
            Canvas.RevealNode(nodeToReveal);
        }
        if (m_newSelection is { } selection)
        {
            m_newSelection = null;
            Canvas.SelectNodes(selection);
            SelectNodes();
        }
        else
        {
            RefreshInspector();
        }
        RefreshNodeTypes(definitions.nodes.definitionIDs);
        GraphStatus.Text = !string.IsNullOrEmpty(source.error) ? source.error : snapshot.isDirty ? "Unsaved changes" : source.status;
    }

    private void OnEditorEvent(Event evnt)
    {
        if (evnt is EditorActionCompletedEvent)
        {
            m_refresh = true;
        }
    }

    private void SelectNodes()
    {
        RefreshInspector();
        Guid document = m_document;
        GraphNodeID[] nodes = Canvas.selectedNodes.ToArray();
        m_enqueue(() =>
        {
            if (m_document == document && TryResolve(document, out _, out ShaderDocument source, out AssetFileEntry entry, out _))
            {
                m_interactions.SetSelection(nodes.Length == 0 ? entry : new ShaderInspectionSelection(source.id, nodes));
            }
        });
    }

    private void QueueTargetAction(string action)
    {
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (TryResolve(document, out _, out _, out AssetFileEntry entry, out _))
            {
                Execute(new EditorActionRequest(action, [EditorObjectReference.Capture(entry)]));
            }
        });
    }

    private void QueueSelectionAction(string action)
    {
        if (m_snapshot is not { } snapshot)
        {
            return;
        }
        Guid document = m_document;
        var selection = new ShaderGraphSelection
        {
            documentID = document,
            revision = snapshot.token,
            nodeIDs = Canvas.selectedNodes.Select(static node => node.value).ToArray(),
            edgeID = Canvas.selectedEdge?.value ?? string.Empty,
            stageID = ActiveStage(snapshot.document)
        };
        m_enqueue(() =>
        {
            if (TryResolve(document, out _, out _, out AssetFileEntry entry, out _))
            {
                Execute(m_interactions.CreateRequest(action, selection, [EditorObjectReference.Capture(entry)]));
            }
        });
    }

    private void QueueNode()
    {
        if (m_snapshot is not { } snapshot || m_selectedNodeType is not { } nodeType)
        {
            return;
        }
        GraphPosition position = Canvas.FindInsertionPosition();
        Guid document = m_document;
        var creation = new ShaderNodeCreation
        {
            documentID = document,
            revision = snapshot.token,
            nodeID = Guid.NewGuid().ToString("N"),
            definitionID = nodeType.id,
            stageID = ActiveStage(snapshot.document),
            x = position.x,
            y = position.y
        };
        QueueDocumentCommand(document, ShaderActionIDs.C_CREATE_NODE, creation);
    }

    private void QueueOutput()
    {
        if (m_snapshot is not { } snapshot || OutputStage.SelectedItem is not ShaderStage stage)
        {
            return;
        }
        GraphPosition position = Canvas.FindInsertionPosition();
        var creation = new ShaderOutputCreation
        {
            documentID = m_document,
            revision = snapshot.token,
            nodeID = Guid.NewGuid().ToString("N"),
            stage = stage,
            x = position.x,
            y = position.y
        };
        QueueDocumentCommand(m_document, ShaderActionIDs.C_CREATE_OUTPUT, creation);
    }

    private void QueuePaste()
    {
        if (m_snapshot is not { } snapshot || m_clipboard is not { } clipboard)
        {
            return;
        }
        Guid document = m_document;
        var paste = new ShaderGraphPaste
        {
            documentID = document,
            revision = snapshot.token,
            stageID = ActiveStage(snapshot.document),
            data = clipboard.data,
            sourceAssetID = clipboard.asset
        };
        QueueDocumentCommand(document, ShaderActionIDs.C_PASTE, paste);
    }

    private void QueueDocumentCommand(
        Guid document,
        string action,
        object argument
    ) => m_enqueue(() =>
    {
        if (TryResolve(document, out _, out _, out AssetFileEntry entry, out _))
        {
            Execute(m_interactions.CreateRequest(action, argument, [EditorObjectReference.Capture(entry)]));
        }
    });

    private void MoveNodes(IReadOnlyDictionary<GraphNodeID, GraphPosition> positions)
        => QueueEdit("Move Shader Nodes", (
            _,
            graph
        ) =>
        {
            foreach ((GraphNodeID node, GraphPosition position) in positions)
            {
                if (graph.FindNode(node) is { } record)
                {
                    record.position = position;
                }
            }
        });

    private void ConnectPorts(
        GraphEndpoint output,
        GraphEndpoint input
    ) {
        ShaderNodePort? from = FindPort(output, GraphPortDirection.Output);
        ShaderNodePort? to = FindPort(input, GraphPortDirection.Input);
        if (from is null || to is null || output.nodeID == input.nodeID
            || (!from.type.IsEquivalentTo(to.type) && to.type.id != "any")
        ) {
            GraphStatus.Text = "Choose a compatible port on another node.";
            return;
        }
        QueueEdit("Connect Shader Nodes", (
            _,
            graph
        ) =>
        {
            foreach (GraphEdgeRecord edge in graph.edges.Where(edge => edge.input == input).ToArray())
            {
                graph.RemoveEdge(edge.id);
            }
            graph.AddEdge(new GraphEdgeRecord(new GraphEdgeID(Guid.NewGuid().ToString("N")), output, input));
        });
    }

    private ShaderNodePort? FindPort(
        GraphEndpoint endpoint,
        GraphPortDirection direction
    ) => m_inspection?.ports.GetValueOrDefault(endpoint.nodeID)?.FirstOrDefault(
        port => port.id == endpoint.portID.value && port.direction == direction
    );

    private void QueueEdit(
        string name,
        Action<ShaderDocuments, GraphDocument> change
    ) {
        if (m_snapshot is not { } snapshot)
        {
            return;
        }
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (TryResolve(document, out ShaderDocuments documents, out ShaderDocument source, out _, out _))
            {
                GraphDocument graph = snapshot.document.Clone();
                change(documents, graph);
                var edit = new ShaderGraphEdit { name = name, assignment = documents.CaptureAssignment(source, graph, snapshot.token) };
                Execute(m_interactions.CreateRequest(ShaderActionIDs.C_EDIT_DRAFT, edit));
            }
        });
    }

    private void Execute(EditorActionRequest request)
    {
        EditorActionResult result = m_interactions.Execute(request);
        if (!result.succeeded)
        {
            m_refresh = false;
            GraphStatus.Text = result.message;
            return;
        }
        if (result.values.TryGetValue("clipboard", out string? copied)
            && result.values.TryGetValue("sourceAssetID", out string? asset)
            && Guid.TryParse(asset, out Guid id)
        ) {
            m_clipboard = new GraphClipboard(Convert.FromBase64String(copied), id);
        }
        if (result.values.TryGetValue("nodeID", out string? node))
        {
            var nodeID = new GraphNodeID(node);
            m_newSelection = [nodeID];
            m_nodeToReveal = nodeID;
        }
        if (request.action is ShaderActionIDs.C_PASTE or ShaderActionIDs.C_DUPLICATE)
        {
            m_newSelection = result.values.Where(static value => value.Key.StartsWith("node/", StringComparison.Ordinal))
                .OrderBy(static value => value.Key, StringComparer.Ordinal)
                .Select(static value => new GraphNodeID(value.Value))
                .ToArray();
        }
        m_refresh = true;
    }

    private void OnCanvasKeyDown(
        object? sender,
        KeyEventArgs e
    ) {
        bool command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        switch (e.Key)
        {
            case Key.S when command:
                QueueTargetAction(ShaderActionIDs.C_SAVE);
                break;
            case Key.Z when command:
                m_enqueue(() => Execute(new EditorActionRequest(shift ? "editor/redo" : "editor/undo")));
                break;
            case Key.Y when command:
                m_enqueue(() => Execute(new EditorActionRequest("editor/redo")));
                break;
            case Key.C when command:
                QueueSelectionAction(ShaderActionIDs.C_COPY);
                break;
            case Key.X when command:
                QueueSelectionAction(ShaderActionIDs.C_CUT);
                break;
            case Key.V when command:
                QueuePaste();
                break;
            case Key.D when command:
                QueueSelectionAction(ShaderActionIDs.C_DUPLICATE);
                break;
            case Key.Back:
            case Key.Delete:
                QueueSelectionAction(ShaderActionIDs.C_DELETE);
                break;
            case Key.F when !command:
                Canvas.FrameAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static string ActiveStage(GraphDocument graph)
        => graph.nodes
            .FirstOrDefault(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)?.id.value ?? string.Empty;

    private static string NodeTitle(string definition)
        => string.Join(
            ' ',
            definition.Split('.')[^1].Split('-').Select(static word => (
                word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]
            ))
        );

    private sealed record GraphClipboard(
        byte[] data,
        Guid asset
    );
}
