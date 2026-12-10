using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Assets;
using Inno.Assets.Pipeline;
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

internal sealed partial class AvaloniaShaderGraphPanel : UserControl, IDisposable
{
    private readonly IEditorInteractionHost m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly Action<ShaderGraphInspectionTarget> m_publishSelection;
    private readonly Func<Guid, string?> m_getCheckUnavailableReason;
    private readonly Action<Guid> m_requestCheck;
    private readonly Action<EditorObjectReference> m_openSource;
    private readonly Action m_refreshShortcuts;
    private EditorDocumentContext[] m_documents = [];
    private Guid m_document;
    private GraphNodeID[]? m_newSelection;
    private GraphNodeID? m_nodeToReveal;
    private ShaderGraphSnapshot? m_snapshot;
    private ShaderGraphInspection? m_inspection;
    private ShaderGraphLabels? m_graphLabels;
    private GraphClipboard? m_clipboard;
    private bool m_updatingDocuments;
    private bool m_frameAfterRefresh;
    private bool m_refresh = true;
    private long m_assetRevision = -1;
    private long m_typeVersion = -1;
    private long m_restoreRevision = -1;
    private string? m_restoreError;

    internal AvaloniaShaderGraphPanel(
        IEditorInteractionHost interactions,
        Action<Action> enqueue,
        Action<ShaderGraphInspectionTarget> publishSelection,
        Func<Guid, string?> getCheckUnavailableReason,
        Action<Guid> requestCheck,
        Action<EditorObjectReference> openSource,
        Action refreshShortcuts
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_publishSelection = publishSelection;
        m_getCheckUnavailableReason = getCheckUnavailableReason;
        m_requestCheck = requestCheck;
        m_openSource = openSource;
        m_refreshShortcuts = refreshShortcuts;
        InitializeComponent();
        m_nodeTypeFlyout = FlyoutBase.GetAttachedFlyout(Canvas) as Flyout
                           ?? throw new InvalidOperationException("Missing node type picker Flyout.");
        ConfigureNodeTypePicker();
        Documents.SelectionChanged += (
            _,
            _
        ) => ChangeDocument();
        GraphViewPicker.SelectionChanged += (
            _,
            _
        ) => ChangeGraphView();
        FormatButton.Click += (
            _,
            _
        ) => QueueSelectionAction(ShaderActionIDs.FORMAT);
        Canvas.KeyDown += OnCanvasKeyDown;
        Canvas.PropertyChanged += (
            _,
            args
        ) =>
        {
            if (args.Property == IsKeyboardFocusWithinProperty)
            {
                m_refreshShortcuts();
            }
        };
        Canvas.ContextRequested += OnCanvasContextRequested;
        Canvas.moveNodes = MoveNodes;
        Canvas.portsConnected += ConnectPorts;
        Canvas.portDisconnected += DisconnectPort;
        Canvas.canConnectPorts = CanConnectPorts;
        Canvas.openNode = QueueOpenSubgraph;
        Canvas.selectionChanged += SelectNodes;
        BackToParent.Click += (
            _,
            _
        ) => ReturnToParent();
        m_interactions.events.dispatched += OnEditorEvent;
    }

    void IDisposable.Dispose()
    {
        m_interactions.events.dispatched -= OnEditorEvent;
        m_nodeTypeFlyout.Hide();
    }

    internal Guid activeAssetID { get; private set; }

    internal bool handlesDocumentShortcuts => m_snapshot?.isAvailable == true && Canvas.IsKeyboardFocusWithin;

    internal void Open(
        Guid document,
        bool inspect = false
    ) {
        m_graphTrail.Clear();
        BackToParent.IsVisible = false;
        ShowDocument(document, inspect);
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
                SetSnapshot(null);
                m_inspection = null;
            }
            Canvas.canEdit = false;
            GraphViewPicker.IsVisible = false;
            FormatButton.IsEnabled = false;
            UnsavedIndicator.IsVisible = false;
            m_refresh = true;
            string emptyStatus = m_document == Guid.Empty && restoreAssetID == Guid.Empty
                                 ? "Open a Shader asset from File."
                                 : "Shader source is unavailable.";
            GraphStatus.Text = m_restoreError ?? emptyStatus;
            return;
        }
        if (m_refresh || m_assetRevision != assetRevision || m_typeVersion != definitions.typeVersion)
        {
            RefreshGraph(documents, source, definitions, m_assetRevision != assetRevision || m_typeVersion != definitions.typeVersion);
            m_assetRevision = assetRevision;
            m_typeVersion = definitions.typeVersion;
            m_refresh = false;
        }
        Canvas.canEdit = !source.readOnly && m_snapshot?.isAvailable == true;
        FormatButton.IsEnabled = Canvas.canEdit && m_snapshot?.document.nodes.Count > 1;
    }

    internal static string NodeTitle(string definition)
        => string.Join(
            ' ',
            definition.Split('.')[^1].Split('-').Select(static word => (
                word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]
            ))
        );

    private void ShowDocument(
        Guid document,
        bool inspect
    ) {
        if (m_document != document)
        {
            SetDocumentView(document);
            m_nodeTypeFlyout.Hide();
            m_restoreError = null;
            m_document = document;
            SetSnapshot(null);
            m_inspection = null;
            m_newSelection = null;
            m_nodeToReveal = null;
            m_frameAfterRefresh = false;
            Canvas.ResetView();
            m_refresh = true;
        }
        if (inspect)
        {
            SelectNodes();
        }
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
                ShowDocument(source.documentID, inspect: false);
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
            Open(m_documents[Documents.SelectedIndex].documentID, inspect: true);
        }
    }

    private void RefreshGraph(
        ShaderDocuments documents,
        ShaderDocument source,
        ShaderGraphDefinitions definitions,
        bool refreshDefinitions
    ) {
        ShaderGraphSnapshot snapshot = documents.Read(source);
        bool editable = !source.readOnly && snapshot.isAvailable;
        if (m_snapshot?.token != snapshot.token || refreshDefinitions || Canvas.canEdit != editable || m_applyViewState)
        {
            RefreshCanvas(documents, source, snapshot, editable);
        }
        if (m_frameAfterRefresh)
        {
            m_frameAfterRefresh = false;
            Canvas.FrameAll();
        }
        RefreshNodeTypes(definitions.nodes.definitionIDs);
        UnsavedIndicator.IsVisible = snapshot.isDirty;
        GraphStatus.Text = snapshot switch
        {
            _ when !string.IsNullOrEmpty(source.error) => source.error,
            { isAvailable: false } => "Shader source is unavailable.",
            { isDirty: true } => "Unsaved changes",
            _ when !string.IsNullOrEmpty(source.status) => source.status,
            _ when source.readOnly => "Read-only",
            _ => "Saved"
        };
    }

    private void RefreshCanvas(
        ShaderDocuments documents,
        ShaderDocument source,
        ShaderGraphSnapshot snapshot,
        bool editable
    ) {
        ShaderGraphInspection inspection = documents.Inspect(source);
        ShaderGraphLabels labels = documents.ReadLabels(snapshot.document, inspection);
        ShaderGraphView? view = UpdateViews(documents, snapshot);
        var nodeFields = new AvaloniaShaderNodeFields(
            editable,
            true,
            () => ReferenceEquals(m_snapshot, snapshot),
            QueueEdit,
            HandleDocumentShortcut
        );
        AvaloniaGraphCanvas.Node[] nodes = snapshot.document.nodes.Where(node => view?.nodes.Contains(node.id) != false)
            .Select(CreateNode)
            .ToArray();
        HashSet<GraphNodeID> visible = nodes.Select(static node => node.record.id).ToHashSet();
        GraphEdgeRecord[] edges = snapshot.document.edges.Where(edge => (
            visible.Contains(edge.input.nodeID) && visible.Contains(edge.output.nodeID)
        )).ToArray();
        AvaloniaGraphCanvas.Group[] groups = documents.ReadGroups(snapshot.document)
            .Select(static group => new AvaloniaGraphCanvas.Group(
                group.title,
                group.nodes.Select(static node => new GraphNodeID(node)).ToHashSet()
            ))
            .ToArray();
        Canvas.canEdit = editable;
        SetSnapshot(snapshot);
        m_inspection = inspection;
        m_graphLabels = labels;
        HashSet<GraphNodeID>? hidden = null;
        if (view is not null)
        {
            hidden = snapshot.document.nodes
                .Select(static node => node.id)
                .Where(id => !visible.Contains(id))
                .ToHashSet();
        }
        Canvas.Present(nodes, snapshot.document.edges, groups, hidden);
        ApplyGraphViewState(visible, edges);
        if (m_nodeToReveal is { } nodeToReveal)
        {
            m_nodeToReveal = null;
            Canvas.RevealNode(nodeToReveal);
        }
        if (m_newSelection is { } selection)
        {
            m_newSelection = null;
            Canvas.SelectNodes(selection.Where(visible.Contains));
            SelectNodes();
        }

        AvaloniaGraphCanvas.Node CreateNode(GraphNodeRecord node)
        {
            IReadOnlyList<ShaderNodePort> ports = inspection.ports.GetValueOrDefault(node.id) ?? [];
            var fields = new StackPanel { Spacing = 3 };
            if (!inspection.nodeErrors.ContainsKey(node.id))
            {
                nodeFields.Add(fields, documents, snapshot.document, node);
            }
            return new AvaloniaGraphCanvas.Node(
                node,
                labels.titles.GetValueOrDefault(node.id) ?? NodeTitle(node.definitionID),
                ports.Select(port => CreatePort(node.id, port, labels)).ToArray(),
                fields.Children.Count == 0 ? null : fields,
                NodeAccent(node.definitionID)
            );
        }
    }

    private void SetSnapshot(ShaderGraphSnapshot? snapshot)
    {
        bool handledShortcuts = handlesDocumentShortcuts;
        m_snapshot = snapshot;
        if (handledShortcuts != handlesDocumentShortcuts)
        {
            m_refreshShortcuts();
        }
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
        Guid document = m_document;
        GraphNodeID[] nodes = Canvas.selectedNodes.ToArray();
        GraphEdgeID? edge = Canvas.selectedEdge;
        m_enqueue(() =>
        {
            UpdateDocuments();
            if (m_document == document && TryResolve(document, out _, out ShaderDocument source, out AssetFileEntry entry, out _))
            {
                if (nodes.Length == 0 && edge is null)
                {
                    m_interactions.SetSelection(entry);
                }
                else
                {
                    m_publishSelection(new ShaderGraphInspectionTarget(new ShaderInspectionSelection(source.id, nodes), edge));
                }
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
        if (m_snapshot is null)
        {
            return;
        }
        Guid document = m_document;
        ShaderGraphSelection selection = CaptureSelection(m_snapshot);
        m_enqueue(() =>
        {
            if (TryResolve(document, out _, out _, out AssetFileEntry entry, out _))
            {
                Execute(m_interactions.CreateRequest(action, selection, [EditorObjectReference.Capture(entry)]));
            }
        });
    }

    private ShaderGraphSelection CaptureSelection(ShaderGraphSnapshot snapshot)
        => new()
    {
        documentID = m_document,
        revision = snapshot.token,
        nodeIDs = Canvas.selectedNodes.Select(static node => node.value).ToArray(),
        edgeID = Canvas.selectedEdge?.value ?? string.Empty,
        stageID = ActiveStage(snapshot.document)
    };

    private void QueueNode(
        string definition,
        GraphPosition position
    ) {
        if (m_snapshot is not { } snapshot || !Canvas.canEdit)
        {
            return;
        }
        Guid document = m_document;
        var creation = new ShaderNodeCreation
        {
            documentID = document,
            revision = snapshot.token,
            nodeID = Guid.NewGuid().ToString("N"),
            definitionID = definition,
            stageID = ActiveStage(snapshot.document),
            x = position.x,
            y = position.y
        };
        QueueDocumentCommand(document, ShaderActionIDs.CREATE_NODE, creation);
    }

    private void QueueOutput(
        ShaderStage stage,
        GraphPosition position
    ) {
        if (m_snapshot is not { } snapshot || !Canvas.canEdit)
        {
            return;
        }
        var creation = new ShaderOutputCreation
        {
            documentID = m_document,
            revision = snapshot.token,
            nodeID = Guid.NewGuid().ToString("N"),
            stage = stage,
            x = position.x,
            y = position.y
        };
        QueueDocumentCommand(m_document, ShaderActionIDs.CREATE_OUTPUT, creation);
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
        QueueDocumentCommand(document, ShaderActionIDs.PASTE, paste);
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

    private bool MoveNodes(IReadOnlyDictionary<GraphNodeID, GraphPosition> positions)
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
        }, Canvas.RejectMove);

    private void ConnectPorts(
        GraphEndpoint output,
        GraphEndpoint input,
        GraphEdgeID? replacing
    ) {
        if (!CanConnectPorts(output, input))
        {
            return;
        }
        QueueEdit("Connect Shader Nodes", (
            _,
            graph
        ) =>
        {
            foreach (GraphEdgeRecord edge in graph.edges.Where(edge => edge.input == input || edge.id == replacing).ToArray())
            {
                graph.RemoveEdge(edge.id);
            }
            graph.AddEdge(new GraphEdgeRecord(replacing ?? new GraphEdgeID(Guid.NewGuid().ToString("N")), output, input));
        });
    }

    private void DisconnectPort(GraphEdgeID edge)
        => QueueEdit("Disconnect Shader Input", (
            _,
            graph
        ) => graph.RemoveEdge(edge));

    private bool CanConnectPorts(
        GraphEndpoint output,
        GraphEndpoint input
    ) {
        ShaderNodePort? from = FindPort(output, GraphPortDirection.Output);
        ShaderNodePort? to = FindPort(input, GraphPortDirection.Input);
        return from is not null && to is not null
               && output.nodeID != input.nodeID
               && from.type.id != "missing"
               && (from.type.IsEquivalentTo(to.type) || to.type.id == "any");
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
    ) => QueueEdit(name, change, null);

    private bool QueueEdit(
        string name,
        Action<ShaderDocuments, GraphDocument> change,
        Action? rejected
    ) {
        if (m_snapshot is not { } snapshot)
        {
            return false;
        }
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (TryResolve(document, out ShaderDocuments documents, out ShaderDocument source, out _, out _))
            {
                GraphDocument graph = snapshot.document.Clone();
                change(documents, graph);
                var edit = new ShaderGraphEdit { name = name, assignment = documents.CaptureAssignment(source, graph, snapshot.token) };
                if (Execute(m_interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit)))
                {
                    return;
                }
            }
            rejected?.Invoke();
        });
        return true;
    }

    private bool Execute(EditorActionRequest request)
    {
        EditorActionResult result = m_interactions.Execute(request);
        if (!result.succeeded)
        {
            m_refresh = false;
            GraphStatus.Text = result.message;
            return false;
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
        if (request.action is ShaderActionIDs.PASTE or ShaderActionIDs.DUPLICATE)
        {
            m_newSelection = result.values.Where(static value => value.Key.StartsWith("node/", StringComparison.Ordinal))
                .OrderBy(static value => value.Key, StringComparer.Ordinal)
                .Select(static value => new GraphNodeID(value.Value))
                .ToArray();
        }
        if (request.action == ShaderActionIDs.FORMAT)
        {
            m_frameAfterRefresh = true;
        }
        m_refresh = true;
        return true;
    }

    private void OnCanvasKeyDown(
        object? sender,
        KeyEventArgs e
    ) {
        if (e.Source is TextBox)
        {
            return;
        }
        HandleDocumentShortcut(e);
        if (e.Handled || !Canvas.IsFocused)
        {
            return;
        }
        bool command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        switch (e.Key)
        {
            case Key.A when command:
                Canvas.SelectAll();
                break;
            case Key.Enter when !command && Canvas.selectedNodes.Count == 1 && QueueOpenSubgraph(Canvas.selectedNodes.Single()):
                break;
            case Key.C when command:
                QueueSelectionAction(ShaderActionIDs.COPY);
                break;
            case Key.X when command:
                QueueSelectionAction(ShaderActionIDs.CUT);
                break;
            case Key.V when command:
                QueuePaste();
                break;
            case Key.D when command:
                QueueSelectionAction(ShaderActionIDs.DUPLICATE);
                break;
            case Key.Back:
            case Key.Delete:
                QueueSelectionAction(ShaderActionIDs.DELETE);
                break;
            case Key.F when !command:
                Canvas.FrameAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void HandleDocumentShortcut(KeyEventArgs args)
    {
        if (!handlesDocumentShortcuts || (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
        {
            return;
        }
        bool shift = (args.KeyModifiers & KeyModifiers.Shift) != 0;
        switch (args.Key)
        {
            case Key.S:
                QueueTargetAction(ShaderActionIDs.SAVE);
                break;
            case Key.Z:
                m_enqueue(() => Execute(new EditorActionRequest(shift ? "editor/redo" : "editor/undo")));
                break;
            case Key.Y:
                m_enqueue(() => Execute(new EditorActionRequest("editor/redo")));
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private string ActiveStage(GraphDocument graph)
    {
        GraphNodeID? scoped = m_viewKey.stage
                              ?? m_views.FirstOrDefault(view => view.stageID is not null && view.pass == m_viewKey.pass)?.stageID;
        return scoped?.value
               ?? graph.nodes.FirstOrDefault(static node => node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)?.id.value
               ?? string.Empty;
    }

    private static IBrush NodeAccent(string definitionID)
    {
        // This hue must stay stable when the workspace or process is reopened.
        uint hash = 2_166_136_261;
        foreach (char character in definitionID)
        {
            hash = unchecked((hash ^ character) * 16_777_619);
        }
        Color accent = new HslColor(1, hash % 360, 0.64, 0.50).ToRgb();
        return new ImmutableSolidColorBrush(accent, 0.31);
    }

    private static AvaloniaGraphCanvas.Port CreatePort(
        GraphNodeID node,
        ShaderNodePort port,
        ShaderGraphLabels labels
    ) {
        string type = port.type.id;
        string brush = type switch
        {
            "bool" => "EditorFocusBrush",
            "int" or "uint" => "EditorConsoleInfoBrush",
            "float" or "any" or "missing" => "EditorSecondaryTextBrush",
            _ when type.Contains("texture", StringComparison.Ordinal) || type.Contains("sampler", StringComparison.Ordinal)
                => "EditorGraphTextureBrush",
            _ => "EditorGraphVectorBrush"
        };
        string label = port.id;
        string prefix = port.direction == GraphPortDirection.Input ? "input_" : "output_";
        if (label.StartsWith(prefix, StringComparison.Ordinal))
        {
            label = label[prefix.Length..];
        }
        label = label.Replace('_', ' ');
        if (label.Length > 0)
        {
            label = char.ToUpperInvariant(label[0]) + label[1..];
        }
        var endpoint = new GraphEndpoint(node, new GraphPortID(port.id));
        return new AvaloniaGraphCanvas.Port(endpoint, port.direction, labels.ports.GetValueOrDefault(endpoint) ?? label, type, brush);
    }

    private sealed record GraphClipboard(
        byte[] data,
        Guid asset
    );
}
