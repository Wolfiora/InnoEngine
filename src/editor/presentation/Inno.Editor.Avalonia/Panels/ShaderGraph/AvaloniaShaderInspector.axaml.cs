using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector : UserControl
{
    private readonly AvaloniaInspectorControls m_inspectorControls = new();
    private readonly ShaderNodeLabels m_nodeLabels = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorObjectReference> m_openSource;
    private readonly Button m_checkGraph = new() { Content = "Check Draft", VerticalAlignment = VerticalAlignment.Center };
    private ShaderGraphInspectionTarget? m_target;
    private ShaderGraphSnapshot? m_snapshot;
    private ShaderGraphInspection? m_inspection;
    private Guid m_document;
    private long m_assetRevision;
    private long m_definitionVersion;
    private bool m_canEdit;

    internal AvaloniaShaderInspector(
        IEditorInteractionHost interactions,
        AvaloniaPresentationContext presentation,
        Action<Action> enqueue,
        Action<EditorObjectReference> openSource
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_openSource = openSource;
        InitializeComponent();
        PreviewSection.Content = null;
        PreviewSection.Content = m_inspectorControls.CreateInspectorSection("Preview", DraftPreview, headerAction: m_checkGraph);
        m_preview = new AvaloniaViewport(interactions, presentation, $"shader-graph-preview/{m_checkOwner:N}") { Height = 160 };
        m_previewReporter = m_previewDiagnostics.CreateReporter(new DiagnosticSource("shader-graph-preview", "Shader Graph Preview"));
        PreviewSurface.Content = m_preview;
        m_checkGraph.Click += (
            _,
            _
        ) => m_enqueue(BeginCheck);
    }

    internal string title { get; private set; } = "Unavailable Shader";

    internal void Show(ShaderGraphInspectionTarget target)
    {
        if (m_target is null || m_target.selection.assetID != target.selection.assetID
            || m_target.edge != target.edge || !m_target.selection.nodes.SequenceEqual(target.selection.nodes)
        ) {
            if (m_target?.selection.assetID != target.selection.assetID)
            {
                ClearCheck();
            }
            m_target = target;
            m_inspection = null;
            EditError.IsVisible = false;
        }
        RefreshDocument();
    }

    internal bool IsShowing(Guid assetID) => m_target?.selection.assetID == assetID;

    internal void RequestCheck(Guid assetID)
    {
        if (IsShowing(assetID) && IsEffectivelyVisible)
        {
            BeginCheck();
        }
    }

    internal void Advance()
    {
        if (m_target is not { } target)
        {
            return;
        }
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            ReleasePreviewTarget();
            return;
        }
        AdvanceCheck(target.selection.assetID);
        AdvancePreview();
    }

    internal void Reset()
    {
        m_target = null;
        m_snapshot = null;
        m_inspection = null;
        m_document = Guid.Empty;
        ClearCheck();
        GraphInspector.Children.Clear();
    }

    internal void Dispose()
    {
        Reset();
        m_previewReporter.Dispose();
    }

    private void RefreshDocument()
    {
        if (m_target is not { } target
            || !TryResolve(target.selection.assetID, out ShaderDocuments documents, out ShaderDocument source, out long assetRevision)
            || !m_interactions.TryGetModule(out ShaderGraphDefinitions? definitions) || definitions is null
        ) {
            m_snapshot = null;
            m_inspection = null;
            m_document = Guid.Empty;
            title = "Unavailable Shader";
            PreviewSection.IsVisible = false;
            ClearCheck();
            RefreshInspector();
            return;
        }

        title = Path.GetFileName(source.path.localPath);
        ShaderGraphSnapshot snapshot = documents.Read(source);
        bool canEdit = !source.readOnly && snapshot.isAvailable;
        if (m_document == source.documentID && m_snapshot?.token == snapshot.token && m_inspection is not null
            && m_canEdit == canEdit && m_assetRevision == assetRevision && m_definitionVersion == definitions.typeVersion
        ) {
            return;
        }
        if (m_document != source.documentID || m_snapshot?.token != snapshot.token
            || m_assetRevision != assetRevision || m_definitionVersion != definitions.typeVersion
        ) {
            ClearCheck();
        }
        m_document = source.documentID;
        m_snapshot = snapshot;
        m_inspection = documents.Inspect(source);
        m_assetRevision = assetRevision;
        m_definitionVersion = definitions.typeVersion;
        m_canEdit = canEdit;
        PreviewSection.IsVisible = snapshot.isAvailable && !m_shaderGraphNodes.IsNodeGraph(snapshot.document);
        RefreshInspector();
    }

    private bool TryResolve(
        Guid assetID,
        out ShaderDocuments documents,
        out ShaderDocument source,
        out long assetRevision
    ) {
        documents = null!;
        source = null!;
        assetRevision = -1;
        if (!m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !m_interactions.TryGetModule(out ShaderDocuments? current) || current is null
            || !assets.pipeline.TryGetInfo(assetID, out AssetInfo? info) || info is null
            || !assets.pipeline.TryGetFileSystemEntry(info.assetPath, out AssetFileEntry entry)
            || !current.TryGet(entry, out source)
        ) {
            return false;
        }
        documents = current;
        assetRevision = assets.pipeline.revision;
        return true;
    }

    private void QueueEdit(
        string name,
        Action<ShaderDocuments, GraphDocument> change
    ) {
        if (!m_canEdit || m_target is not { } target || m_snapshot is not { } snapshot)
        {
            return;
        }
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (!TryResolve(target.selection.assetID, out ShaderDocuments documents, out ShaderDocument source, out _)
                || source.documentID != document
            ) {
                return;
            }
            GraphDocument graph = snapshot.document.Clone();
            change(documents, graph);
            var edit = new ShaderGraphEdit { name = name, assignment = documents.CaptureAssignment(source, graph, snapshot.token) };
            EditorActionResult result = m_interactions.Execute(m_interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit));
            EditError.Text = result.message;
            EditError.IsVisible = !result.succeeded;
        });
    }
}
