using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Graph.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Editor.Shaders.ImGui;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorModule("rendering.shader-workspace", order: 180)]
internal sealed partial class ShaderEditorWorkspace : EditorModule
{
    private readonly Dictionary<Guid, Draft> m_drafts = [];
    private readonly Dictionary<Guid, ViewState> m_views = [];
    private readonly TypeCatalog m_types;
    private readonly EditorShaderCompilation m_compilation;
    internal readonly ShaderDocuments documents;
    internal readonly AssetImportSettingsEdits importSettings;
    internal readonly IEditorPreviewService previews;
    internal readonly AssetPipeline assets;
    internal readonly ShaderGraphDefinitions definitions;
    internal readonly SerializationRegistry serialization;
    internal readonly EditorInteractions interactions;
    private Guid? m_checkDraftID;
    private LifetimeScope? m_lifetime;
    internal ShaderNodeDrawerRegistry? drawers;
    internal ShaderClipboardData? clipboard;

    internal ShaderEditorWorkspace(
        AssetPipeline assets,
        SerializationRegistry serialization,
        TypeCatalog types,
        ShaderDocuments documents,
        ShaderGraphDefinitions definitions,
        EditorInteractions interactions,
        EditorShaderCompilation compilation,
        AssetImportSettingsEdits importSettings,
        IEditorPreviewService previews
    ) {
        this.assets = assets;
        this.definitions = definitions;
        this.documents = documents;
        this.serialization = serialization;
        this.interactions = interactions;
        m_types = types;
        m_compilation = compilation;
        this.importSettings = importSettings;
        this.previews = previews;
    }

    internal string checkStatus { get; private set; } = "Checking the current Shader draft…";
    internal SerializationContext context => AssetSerializationContext.Create(assets);

    /// <inheritdoc/>
    protected override void OnStart(EditorContext editor)
    {
        m_lifetime = new();
        try
        {
            drawers = m_lifetime.Own(new ShaderNodeDrawerRegistry(m_types));
            EventHub operations = m_lifetime.Own(interactions.events.CreateHub(int.MaxValue - 1));
            operations.Listen<EditorOperationPreparingEvent>(_ => CompleteCanvasEdits());
            operations.Listen<EditorActionCompletedEvent>(OnNodeCreated);
        }
        catch (Exception failure)
        {
            try
            {
                m_lifetime.Dispose();
            }
            catch (Exception retirement)
            {
                throw new AggregateException(failure, retirement);
            }

            throw;
        }
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext editor)
    {
        if (TryGetCheckDraft(out Draft checking))
        {
            EditorShaderDraftCompilationSnapshot result = Check(checking);
            if (result.state != EditorShaderCompilationState.Compiling)
            {
                PublishCheck(checking, result);
                checkStatus = result.state == EditorShaderCompilationState.Succeeded
                              ? "Shader check completed."
                              : "Shader check failed. See Console diagnostics.";
                CloseCheck();
            }
        }
        foreach (Draft draft in m_drafts.Values.ToArray())
        {
            if (RetireClosedView(draft))
            {
                continue;
            }
            if (draft.checkedRevision != ulong.MaxValue && draft.checkedRevision != documents.Read(draft.source).revision)
            {
                ReleasePreview(draft);
            }
        }
    }

    /// <inheritdoc/>
    protected override void Capture(EditorState state)
    {
        foreach (Draft draft in m_drafts.Values)
        {
            RememberView(draft);
        }
        state.Set("views", m_views.Values.ToArray());
    }

    /// <inheritdoc/>
    protected override void Restore(EditorState state)
    {
        m_views.Clear();
        foreach (ViewState view in state.Get("views", Array.Empty<ViewState>()))
        {
            if (view.assetID != Guid.Empty && float.IsFinite(view.x) && float.IsFinite(view.y) && float.IsFinite(view.zoom))
            {
                m_views[view.assetID] = view;
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext editor)
    {
        m_checkDraftID = null;
        foreach (Draft draft in m_drafts.Values)
        {
            CancelCanvasEdit(draft);
            ReleasePreview(draft);
        }
        m_lifetime?.Dispose();
        m_lifetime = null;
        drawers = null;
        m_drafts.Clear();
    }

    internal EditorShaderDraftCompilationSnapshot? Preview(Draft draft)
    {
        ShaderGraphSnapshot controller = documents.Read(draft.source);
        return draft.checkedRevision == controller.revision && draft.checkedState is not null ? draft.preview : null;
    }

    internal EditorShaderDraftCompilationSnapshot Check(Draft draft)
    {
        ShaderGraphSnapshot controller = documents.Read(draft.source);
        if (ShaderGraphNodes.IsNodeGraph(controller.document))
        {
            EditorShaderDraftCompilationSnapshot nodeSnapshot;
            try
            {
                _ = ShaderGraphNodes.ReadInterface(controller.document, serialization, context);
                nodeSnapshot = new(EditorShaderCompilationState.Succeeded, false, [], null);
            }
            catch (Exception failure) when ((failure is InvalidOperationException
                                             or ArgumentException
                                             or FormatException
                                             or NotSupportedException)
                                            && RetirementPendingException.Find(failure) is null)
            {
                nodeSnapshot = new(
                    EditorShaderCompilationState.Failed,
                    false,
                    [new ShaderDiagnostic("SHADER_GRAPH_NODE_INTERFACE", DiagnosticSeverity.Error, failure.Message)],
                    null
                );
            }

            draft.checkedRevision = controller.revision;
            draft.checkedState = nodeSnapshot.state;
            return draft.preview = nodeSnapshot;
        }

        EditorShaderDraftCompilationSnapshot snapshot = m_compilation.RequestDraft(
            draft.source.id,
            controller.document,
            controller.revision,
            RenderShaderVariant.empty
        );
        if (snapshot.state == EditorShaderCompilationState.Compiling)
        {
            return snapshot;
        }
        draft.checkedRevision = controller.revision;
        draft.checkedState = snapshot.state;
        if (snapshot.state == EditorShaderCompilationState.Failed)
        {
            // The compiler may retain a last-good candidate for its own transactional cache, but a
            // failed explicit Check must never present that candidate as the current draft preview.
            m_compilation.ReleaseDraft(draft.source.id);
            snapshot = new(EditorShaderCompilationState.Failed, false, snapshot.diagnostics, null);
        }

        return draft.preview = snapshot;
    }

    internal void ShowCheck(Draft draft)
    {
        m_checkDraftID = draft.source.id;
        checkStatus = "Checking the current Shader draft…";
    }

    internal bool TryGetCheckDraft(out Draft draft)
    {
        draft = null!;
        return m_checkDraftID is Guid id && m_drafts.TryGetValue(id, out draft!);
    }

    internal void CloseCheck() => m_checkDraftID = null;

    internal void ReleasePreview(Draft draft)
    {
        m_compilation.ReleaseDraft(draft.source.id);
        draft.preview = null;
        draft.checkedRevision = ulong.MaxValue;
        draft.checkedState = null;
    }

    internal void RefreshCompilation(Draft draft)
    {
        long now = Stopwatch.GetTimestamp();
        if (now < draft.nextCompilationPoll)
        {
            return;
        }
        draft.nextCompilationPoll = now + Stopwatch.Frequency / 4;
        draft.diagnostics = [];
        try
        {
            GraphDocument document = documents.Read(draft.source).document;
            if (ShaderGraphNodes.IsNodeGraph(document))
            {
                _ = ShaderGraphNodes.ReadInterface(document, serialization, context);
                draft.compilationStatus = "Reusable node · interface valid";
                draft.compilationDiagnostics = string.Empty;
                return;
            }

            if (!assets.TryGetInfo(draft.source.id, out AssetInfo? info) || info is null)
            {
                draft.compilationStatus = "Source unavailable";
                return;
            }

            if (info.status != AssetImportStatus.Imported)
            {
                draft.compilationStatus = "Import " + info.status + " · see diagnostics";
                draft.compilationDiagnostics = string.Join("\n", info.diagnostics);
                return;
            }

            if (!assets.TryLoad(draft.source.id, out ShaderAsset? shader) || shader is null || shader.isMissing)
            {
                draft.compilationStatus = "Waiting for import";
                return;
            }

            // Compilation observes only the imported asset, never the unsaved document.
            EditorShaderCompilationSnapshot snapshot = m_compilation.Request(shader, RenderShaderVariant.empty);
            draft.compilationStatus = snapshot.state switch
            {
                EditorShaderCompilationState.Compiling => "Compiling…",
                EditorShaderCompilationState.Succeeded => "Compiled",
                _ => "Compilation failed"
            };
            draft.compilationDiagnostics = string.Join(
                "\n",
                snapshot.diagnostics.Select(static value => value.code + ": " + value.message)
            );
            draft.diagnostics = snapshot.diagnostics.ToArray();
        }
        catch (Exception failure) when ((failure is IOException or InvalidOperationException or ArgumentException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            draft.compilationStatus = "Compilation unavailable";
            draft.compilationDiagnostics = failure.Message;
        }
    }

    internal void RemoveNodes(Draft draft)
    {
        if (draft.canvas.selectedNodes.Count == 0 && draft.selectedEdge is null)
        {
            return;
        }
        ShaderGraphSnapshot controller = documents.Read(draft.source);
        GraphDocument candidate = ShaderGraphBindings.RemoveNodes(controller.document, draft.canvas.selectedNodes, serialization, context);
        if (draft.selectedEdge is GraphEdgeID edge)
        {
            candidate.RemoveEdge(edge);
        }
        ShaderCanvasGroup[] groups = GroupShaderNodes.Read(this, candidate).Select(group =>
        {
            group.nodes = group.nodes.Where(id => candidate.FindNode(new GraphNodeID(id)) is not null).ToArray();
            return group;
        }).Where(static group => group.nodes.Length != 0).ToArray();
        candidate.SetMetadata(GroupShaderNodes.C_GROUPS, ShaderGraphDocument.Encode(groups, serialization, context));
        if (draft.selectedGroupID.Length != 0 && !groups.Any(group => group.id == draft.selectedGroupID))
        {
            draft.selectedGroupID = string.Empty;
        }
        Apply(draft, controller, candidate, "Delete Shader Nodes");
        if (draft.activeStage is GraphNodeID stage && controller.document.FindNode(stage) is null)
        {
            draft.activeStage = null;
        }
        draft.navigation.Cancel();
        draft.pointer.Cancel();
    }

    internal Draft Open(AssetFileEntry entry)
    {
        ShaderDocument source = documents.Open(entry);
        if (m_drafts.TryGetValue(source.id, out Draft? existing) && ReferenceEquals(existing.source, source))
        {
            return existing;
        }
        if (existing is not null)
        {
            RememberView(existing);
            CancelCanvasEdit(existing);
            ReleasePreview(existing);
        }
        var draft = new Draft(source);
        if (m_views.TryGetValue(source.id, out ViewState view))
        {
            draft.canvas.SetViewport(new GraphPosition(view.x, view.y), view.zoom);
        }
        else
        {
            draft.frameRequested = true;
        }
        m_drafts[source.id] = draft;
        return draft;
    }

    internal bool TryOpen(
        AssetFileEntry entry,
        out Draft draft
    ) {
        draft = null!;
        if (!assets.TryGetInfo(entry.assetPath, out AssetInfo? info) || info is null)
        {
            return false;
        }
        draft = Open(entry);
        return true;
    }

    internal bool TryGet(
        AssetFileEntry entry,
        out Draft draft
    ) {
        draft = null!;
        return assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
               && info is not null
               && m_drafts.TryGetValue(info.persistentID, out draft!)
               && documents.TryGet(entry, out ShaderDocument source)
               && ReferenceEquals(source, draft.source);
    }

    private bool RetireClosedView(Draft draft)
    {
        if (interactions.documents.documents.Any(document => document.documentID == draft.source.documentID))
        {
            return false;
        }
        RememberView(draft);
        CancelCanvasEdit(draft);
        ReleasePreview(draft);
        m_drafts.Remove(draft.source.id);
        return true;
    }

    private void RememberView(Draft draft)
        => m_views[draft.source.id] = new(draft.source.id, draft.canvas.pan.x, draft.canvas.pan.y, draft.canvas.zoom);

    private static void PublishCheck(
        Draft draft,
        EditorShaderDraftCompilationSnapshot snapshot
    ) {
        var diagnostics = new List<Diagnostic>(Math.Max(1, snapshot.diagnostics.Count));
        for (int index = 0; index < snapshot.diagnostics.Count; index++)
        {
            ShaderDiagnostic shader = snapshot.diagnostics[index];
            DiagnosticLocation? location = shader.location is ShaderSourceLocation source
                                           ? new DiagnosticLocation(source.assetPath, source.line, source.column)
                                           : null;
            diagnostics.Add(
                shader.severity switch
                {
                    DiagnosticSeverity.Info => Diagnostic.Info(shader.code, shader.message, location),
                    DiagnosticSeverity.Warning => Diagnostic.Warning(shader.code, shader.message, location),
                    DiagnosticSeverity.Error => Diagnostic.Error(shader.code, shader.message, location),
                    _ => Diagnostic.Error(shader.code, shader.message, location)
                }
            );
        }

        if (diagnostics.Count == 0)
        {
            diagnostics.Add(
                snapshot.state == EditorShaderCompilationState.Succeeded
                ? Diagnostic.Info("SHADER_CHECK_SUCCEEDED", "Shader check completed without diagnostics.")
                : Diagnostic.Error("SHADER_CHECK_FAILED", "Shader check failed without a compiler diagnostic.")
            );
        }

        Diagnostics.Set(draft.source.id, "Shader Check", diagnostics, draft.source.path.ToString());
    }

    private readonly record struct ViewState(
        Guid assetID,
        float x,
        float y,
        float zoom
    );

    internal sealed class Draft(ShaderDocument source)
    {
        internal readonly ShaderDocument source = source;
        internal readonly HashSet<GraphNodeID> expandedPreviews = [];
        internal readonly GraphCanvasState canvas = new();
        internal readonly EditorPlanarNavigation navigation = new();
        internal readonly GraphCanvasLayout layout = new();
        internal readonly Dictionary<GraphNodeID, ShaderNodePort[]> ports = [];
        internal readonly HashSet<GraphEndpoint> missingPorts = [];
        internal readonly Dictionary<GraphNodeID, string> nodeErrors = [];
        internal string compilationStatus = "Waiting for import";
        internal string compilationDiagnostics = string.Empty;
        internal ShaderDiagnostic[] diagnostics = [];
        internal ulong checkedRevision = ulong.MaxValue;
        internal EditorShaderCompilationState? checkedState;
        internal EditorShaderDraftCompilationSnapshot? preview;
        internal long nextCompilationPoll;
        internal GraphEndpoint? createFromPort;
        internal GraphEdgeID? selectedEdge;
        internal bool frameRequested;
        internal ShaderCanvasGroup[] groups = [];
        internal string selectedGroupID = string.Empty;
        internal Guid settingsSource;
        internal byte[] sourceSettings = [];
        internal string sourceSettingsFingerprint = string.Empty;
        internal string sourceSettingsStatus = string.Empty;
        internal GraphPosition menuPosition;
        internal GraphNodeID? activeStage;
        internal string inspectedPass = string.Empty;
        internal GraphNodeID[] inspectedNodes = [];
        internal ShaderInspectionSelection? inspectionSelection;
        internal string valueGesture = Guid.NewGuid().ToString("N");
        private GraphCanvasPointerController? m_pointer;
        internal IReadOnlyDictionary<GraphNodeID, GraphPosition>? pendingMove;
        internal EditorEditGesture? canvasGesture;
        internal ShaderGraphSnapshot? editSnapshot;
        internal (GraphEndpoint output, GraphEndpoint input)? pendingLink;
        internal ulong layoutRevision = ulong.MaxValue;
        internal long layoutAssetRevision = long.MinValue;
        internal long layoutTypeRevision = long.MinValue;
        internal GraphNodeID? resizingNode;
        internal float resizeStartWidth;
        internal float resizePreviewWidth;
        internal Vector2 resizePointerStart;

        internal ulong portRevision = ulong.MaxValue;
        internal long assetRevision = long.MinValue;
        internal long typeRevision = long.MinValue;

        internal GraphCanvasPointerController pointer => m_pointer ??= new(canvas);
    }
}
