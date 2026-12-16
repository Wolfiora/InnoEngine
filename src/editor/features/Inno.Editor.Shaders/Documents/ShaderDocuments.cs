using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Owns Shader source documents, recovery, port interpretation and shared History without a presentation or rendering device.
/// </summary>
/// <remarks>
/// Access uses the workspace owner thread. Document handles belong to one activation and cannot be reused after closing or retirement.
/// Source writes use the shared document actions; opening and inspection never compile a device artifact.
/// </remarks>
[EditorModule("rendering.shader-documents", order = 170)]
public sealed partial class ShaderDocuments : EditorModule
{
    internal const string PORT_SNAPSHOT = "inno.editor.ports";
    private const string NODE_DIAGNOSTIC_GROUP = "Shader Nodes";
    private readonly ShaderGraphAutoLayout m_shaderGraphAutoLayout = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphClipboard m_shaderGraphClipboard = new();
    private readonly ShaderGraphNodes m_shaderGraphNodes = new();
    private readonly ShaderGraphBindings m_shaderGraphBindings = new();
    private readonly ShaderGraphPrograms m_shaderGraphPrograms = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly AtomicFile m_atomicFile = new();
    private readonly Dictionary<Guid, ShaderDocument> m_drafts = [];
    private readonly HashSet<AssetPath> m_pendingImports = [];
    private GraphEditorModule m_graphs = default!;
    private ShaderGraphSourceStore m_sources = default!;
    private ShaderGraphDefinitions m_definitions = default!;
    private AssetPipeline m_assets = default!;
    private SerializationRegistry m_serialization = default!;
    private IEditorInteractionHost m_interactions = default!;
    private long m_sourceRevision = long.MinValue;
    private IDisposable? m_registration;

    /// <summary>
    /// Opens or returns the Shader source document for the supplied project entry.
    /// </summary>
    /// <param name="entry">
    /// Current workspace source entry.
    /// </param>
    /// <returns>
    /// The resolved owner value or whether the requested document is available.
    /// </returns>
    public ShaderDocument Open(AssetFileEntry entry) => Open(entry, AssetID(entry));

    /// <summary>
    /// Opens a Shader source when its persistent asset identity is available.
    /// </summary>
    /// <param name="entry">
    /// Current workspace source entry.
    /// </param>
    /// <param name="draft">
    /// Receives the borrowed active document when identity is available.
    /// </param>
    /// <returns>
    /// The resolved owner value or whether the requested document is available.
    /// </returns>
    public bool TryOpen(
        AssetFileEntry entry,
        out ShaderDocument draft
    ) {
        draft = null!;
        if (!m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info) || info is null)
        {
            return false;
        }
        draft = Open(entry, info.persistentID);
        return true;
    }

    /// <summary>
    /// Resolves the persistent source identity of a project entry.
    /// </summary>
    /// <param name="entry">
    /// Current workspace source entry.
    /// </param>
    /// <returns>
    /// The resolved owner value or whether the requested document is available.
    /// </returns>
    public Guid AssetID(AssetFileEntry entry)
        => m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
           && info is not null ? info.persistentID : throw new InvalidOperationException("The shader asset identity is not available yet.");

    /// <summary>
    /// Finds an already open source document without creating a view or modifying History.
    /// </summary>
    /// <param name="entry">
    /// Current workspace source entry.
    /// </param>
    /// <param name="draft">
    /// Receives the borrowed document when already open.
    /// </param>
    /// <returns>
    /// The resolved owner value or whether the requested document is available.
    /// </returns>
    public bool TryGet(
        AssetFileEntry entry,
        out ShaderDocument draft
    ) {
        draft = null!;
        return m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info)
               && info is not null
               && m_drafts.TryGetValue(info.persistentID, out draft!);
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext editor)
    {
        AssetPipeline assets = editor.services.Get<AssetPipeline>();
        SerializationRegistry serialization = editor.services.Get<SerializationRegistry>();
        GraphEditorModule graphs = editor.modules.Get<GraphEditorModule>();
        ShaderGraphDefinitions definitions = editor.modules.Get<ShaderGraphDefinitions>();
        IEditorInteractionHost interactions = editor.services.Get<IEditorInteractionHost>();
        m_assets = assets;
        m_serialization = serialization;
        m_interactions = interactions;
        m_graphs = graphs;
        m_sources = new(assets, serialization);
        m_definitions = definitions;
        m_registration = m_interactions.documents.RegisterProvider(new Provider(this));
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext editor)
    {
        foreach (AssetPath path in m_pendingImports.ToArray())
        {
            m_pendingImports.Remove(path);
            try
            {
                _ = m_assets.Import(path);
            }
            catch (Exception failure) when ((failure is IOException
                                             or UnauthorizedAccessException
                                             or InvalidOperationException
                                             or FormatException)
                                            && RetirementPendingException.Find(failure) is null)
            {
                foreach (ShaderDocument draft in m_drafts.Values.Where(draft => draft.path == path))
                {
                    draft.error = "Import failed: " + failure.Message;
                }
            }
        }
        if (m_sourceRevision != m_assets.revision)
        {
            SynchronizeSources();
            m_sourceRevision = m_assets.revision;
        }
        foreach (ShaderDocument draft in m_drafts.Values)
        {
            if (Controller(draft).revision != draft.observedRevision)
            {
                Observe(draft);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext editor)
    {
        foreach (ShaderDocument draft in m_drafts.Values)
        {
            GraphDocumentController controller = Controller(draft);
            if (IsDirty(draft, controller))
            {
                PreserveRecovery(draft, controller);
            }
            else if (controller.revision != draft.observedRevision)
            {
                Observe(draft);
            }
            ClearNodeDiagnostics(draft);
        }
        m_registration?.Dispose();
        m_registration = null;
        m_drafts.Clear();
    }

    private SerializationContext context => m_assetSerializationContext.Create(m_assets);

    /// <summary>
    /// Borrows the existing graph owner for this active document; closed or retired handles fail.
    /// </summary>
    /// <param name="draft">
    /// Active source handle from this owner.
    /// </param>
    /// <returns>
    /// The resolved owner value or whether the requested document is available.
    /// </returns>
    private GraphDocumentController Controller(ShaderDocument draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!m_drafts.TryGetValue(draft.id, out ShaderDocument? current) || !ReferenceEquals(current, draft))
        {
            throw new InvalidOperationException("The Shader document handle is closed or belongs to another generation.");
        }
        bool found = m_graphs.TryOpenDocument(draft.id, m_interactions.history, out GraphDocumentController? controller);
        return found ? controller! : throw new InvalidOperationException("The Shader graph document is not available.");
    }

    /// <summary>
    /// Synchronizes document dirty state and recovery after an owner-thread graph operation; never saves the source asset.
    /// </summary>
    /// <param name="draft">
    /// Active document handle owned by this workspace.
    /// </param>
    private void Observe(ShaderDocument draft)
    {
        GraphDocumentController controller = Controller(draft);
        draft.observedRevision = controller.revision;
        bool dirty = IsDirty(draft, controller);
        m_interactions.documents.SetDirty(draft.documentID, dirty);
        if (!dirty)
        {
            string recovery = RecoveryPath(draft.id);
            if (File.Exists(recovery))
            {
                File.Delete(recovery);
            }
            return;
        }

        try
        {
            PreserveRecovery(draft, controller);
            draft.error = draft.hasSourceConflict
                          ? "Source changed externally · reload from disk or copy these edits to a project shader"
                          : string.Empty;
        }
        catch (Exception failure) when ((failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            draft.error = "Recovery could not be written: " + failure.Message;
        }
    }

    private bool Save(ShaderDocument draft)
    {
        GraphDocumentController controller = Controller(draft);
        if (!IsDirty(draft, controller))
        {
            return true;
        }
        try
        {
            PreserveRecovery(draft, controller);
            if (!controller.isAvailable)
            {
                throw new IOException("The shader source is unavailable. Recovery and history are retained until it returns.");
            }
            draft.hash = m_sources.Save(draft.path, CaptureSource(draft, controller.document), draft.hash);
            draft.hasSourceConflict = false;
            controller.MarkSaved();
            draft.observedRevision = controller.revision;
            m_pendingImports.Add(draft.path);
            draft.error = string.Empty;
            draft.status = "Saved";
            string recovery = RecoveryPath(draft.id);
            if (File.Exists(recovery))
            {
                File.Delete(recovery);
            }
            // Import runs at the next editor update, independently of persistence success and watcher timing.
            return true;
        }
        catch (Exception failure) when ((failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            draft.error = failure.Message;
            draft.status = "Not saved · recovery retained";
            return false;
        }
    }

    private bool Reload(ShaderDocument draft)
    {
        try
        {
            ShaderGraphSourceSnapshot source = m_sources.Read(draft.path);
            GraphDocumentController controller = Controller(draft);
            controller.ReplaceDocument(source.document, "Reload Shader From Disk");
            controller.MarkSaved();
            draft.hash = source.contentHash;
            draft.hasSourceConflict = false;
            draft.readOnly = source.isReadOnly;
            draft.observedRevision = controller.revision;
            draft.error = string.Empty;
            draft.status = "Reloaded · compilation is separate";
            string recovery = RecoveryPath(draft.id);
            if (File.Exists(recovery))
            {
                File.Delete(recovery);
            }
            return true;
        }
        catch (Exception failure) when ((failure is IOException or UnauthorizedAccessException or InvalidOperationException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            draft.error = failure.Message;
            return false;
        }
    }

    private void Open(EditorDocumentContext document)
    {
        if (m_drafts.ContainsKey(document.assetID))
        {
            return;
        }
        AssetPath path = AssetPath.Parse(document.assetPath);
        string recoveryPath = RecoveryPath(document.assetID);
        RecoveryData? recovery = null;
        if (File.Exists(recoveryPath))
        {
            recovery = m_serialization.Deserialize<RecoveryData>(File.ReadAllBytes(recoveryPath));
            if (recovery.assetId != document.assetID)
            {
                throw new InvalidDataException("Shader recovery identity does not match its document.");
            }
        }

        if (m_assets.TryGetInfo(document.assetID, out AssetInfo? info) && info is not null && info.status != AssetImportStatus.Missing)
        {
            path = info.assetPath;
            m_interactions.documents.UpdateAssetPath(document.documentID, path.ToString());
        }

        ShaderGraphSourceSnapshot? source = null;
        string missing = string.Empty;
        try
        {
            source = m_sources.Read(path);
        }
        catch (Exception failure) when ((recovery is not null
                                         && failure is IOException or InvalidOperationException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            missing = failure.Message;
        }

        GraphDocumentController controller = m_graphs.OpenDocument(
            document.assetID,
            source?.document ?? new GraphDocument(),
            m_interactions.history
        );
        string staleRecovery = string.Empty;
        bool canRecover = recovery is not null && (source is null || recovery.hash == source.contentHash);
        if (canRecover && !controller.isDirty)
        {
            controller.ReplaceDocument(m_graphCodec.Decode(recovery!.graph, m_serialization), "Recover Shader Edits");
        }
        else if (recovery is not null)
        {
            staleRecovery = ArchiveStaleRecovery(document.assetID, recoveryPath);
        }
        var draft = new ShaderDocument(
            document.assetID,
            document.documentID,
            path,
            recovery?.hash ?? source!.contentHash,
            source?.isReadOnly ?? true
        )
        {
            observedRevision = controller.revision
        };
        m_drafts.Add(draft.id, draft);
        if (canRecover)
        {
            Observe(draft);
        }
        else if (staleRecovery.Length != 0)
        {
            draft.hash = source!.contentHash;
            draft.status = "Source updated · stale recovery was not applied";
            draft.error = "An unsaved recovery belonged to an older source revision and was archived at: " + staleRecovery;
        }

        if (source is null)
        {
            m_graphs.SetAvailability(draft.id, false);
            draft.error = "Recovery restored · source unavailable: " + missing;
        }
    }

    private ShaderDocument Open(
        AssetFileEntry entry,
        Guid id
    ) {
        if (m_drafts.TryGetValue(id, out ShaderDocument? existing))
        {
            return existing;
        }
        EditorDocumentContext document = m_interactions.documents.Open(entry.assetPath.ToString(), id);
        return m_drafts[document.assetID];
    }

    private void PreserveRecovery(
        ShaderDocument draft,
        GraphDocumentController controller
    ) => m_atomicFile.WriteAllBytes(
        RecoveryPath(draft.id),
        m_serialization.Serialize(
            new RecoveryData
            {
                assetId = draft.id,
                path = draft.path.ToString(),
                hash = draft.hash,
                graph = m_graphCodec.Encode(CaptureSource(draft, controller.document), m_serialization)
            }
        )
    );

    private GraphDocument CaptureSource(
        ShaderDocument draft,
        GraphDocument graph
    ) {
        RefreshPorts(draft);
        GraphDocument snapshot = graph.Clone();
        foreach (GraphNodeRecord node in snapshot.nodes)
        {
            if (draft.portSnapshots.TryGetValue(node.id, out ShaderPortSnapshot[]? ports))
            {
                node.SetValue(PORT_SNAPSHOT, m_shaderGraphDocument.Encode(ports, m_serialization, context));
            }
        }
        return snapshot;
    }

    private string RecoveryPath(Guid id) => Path.Combine(m_assets.libraryRoot, "Editor", "ShaderRecovery", id.ToString("N") + ".inno");

    private void SynchronizeSources()
    {
        if (m_drafts.Count == 0)
        {
            return;
        }
        Dictionary<Guid, AssetFileEntry> entries = [];
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(includeDirectories: false))
        {
            if (entry.extension == ".ishader" && m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info) && info is not null)
            {
                entries.Add(info.persistentID, entry);
            }
        }
        foreach (ShaderDocument draft in m_drafts.Values)
        {
            GraphDocumentController controller = Controller(draft);
            if (!entries.TryGetValue(draft.id, out AssetFileEntry? entry))
            {
                m_graphs.SetAvailability(draft.id, false);
                draft.readOnly = true;
                draft.error = "Source missing · graph and undo history retained";
                continue;
            }

            try
            {
                bool wasMissing = !controller.isAvailable;
                m_graphs.SetAvailability(draft.id, true);
                draft.path = entry.assetPath;
                m_interactions.documents.UpdateAssetPath(draft.documentID, draft.path.ToString());
                ShaderGraphSourceSnapshot source = m_sources.Read(draft.path);
                draft.readOnly = source.isReadOnly;
                if (source.contentHash == draft.hash)
                {
                    if (draft.hasSourceConflict)
                    {
                        draft.hasSourceConflict = false;
                        draft.error = string.Empty;
                        Observe(draft);
                    }
                    else if (wasMissing)
                    {
                        draft.error = string.Empty;
                    }
                    continue;
                }

                if (IsDirty(draft, controller))
                {
                    draft.hasSourceConflict = true;
                    Observe(draft);
                    continue;
                }

                m_graphs.RebindDocument(draft.id, source.document);
                draft.hash = source.contentHash;
                draft.observedRevision = controller.revision;
                draft.error = string.Empty;
                draft.status = "Source updated · compilation is separate";
            }
            catch (Exception failure) when ((failure is IOException
                                             or UnauthorizedAccessException
                                             or InvalidOperationException
                                             or FormatException)
                                            && RetirementPendingException.Find(failure) is null)
            {
                draft.error = failure.Message;
            }
        }
    }

    private static bool IsDirty(
        ShaderDocument draft,
        GraphDocumentController controller
    ) => controller.isDirty || draft.hasSourceConflict;

    private static string ArchiveStaleRecovery(
        Guid id,
        string recoveryPath
    ) {
        string directory = Path.GetDirectoryName(recoveryPath)
                           ?? throw new InvalidOperationException("The Shader recovery directory is unavailable.");
        string archive = Path.Combine(directory, id.ToString("N") + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".stale.inno");
        File.Move(recoveryPath, archive);
        return archive;
    }

    private static void ClearNodeDiagnostics(ShaderDocument draft) => Diagnostics.Clear(draft.id, NODE_DIAGNOSTIC_GROUP);

    private sealed class Provider(ShaderDocuments owner) : EditorDocumentProvider
    {
        /// <inheritdoc/>
        public override bool supportsRevert => true;

        /// <summary>
        /// Gets the stable identity used to reference this value across subsystem boundaries.
        /// </summary>
        public override string id => "inno.shader.graph";

        /// <summary>
        /// Checks whether this document handler supports the selected asset.
        /// </summary>
        /// <param name="assetPath">
        /// The asset path text validated by the can open operation.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the documented condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        public override bool CanOpen(string assetPath) => assetPath.EndsWith(".ishader", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Opens the requested resource and establishes its active lifetime.
        /// </summary>
        /// <param name="context">
        /// The operation scope that provides state, services, and ownership boundaries.
        /// </param>
        public override void Open(EditorDocumentContext context) => owner.Open(context);

        /// <summary>
        /// Persists the supplied value through the configured storage contract.
        /// </summary>
        /// <param name="context">
        /// The operation scope that provides state, services, and ownership boundaries.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the documented condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        public override bool Save(EditorDocumentContext context) => owner.Save(owner.m_drafts[context.assetID]);

        /// <summary>
        /// Restores the draft from the latest imported asset state.
        /// </summary>
        /// <param name="context">
        /// The operation scope that provides state, services, and ownership boundaries.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the documented condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        public override bool Revert(EditorDocumentContext context) => owner.Reload(owner.m_drafts[context.assetID]);

        /// <summary>
        /// Closes the active resource and releases its operation-scoped state.
        /// </summary>
        /// <param name="context">
        /// The operation scope that provides state, services, and ownership boundaries.
        /// </param>
        public override void Close(EditorDocumentContext context)
        {
            // The shared host already applied Save/Discard/Cancel policy. Close must never turn Discard into Save.
            if (!owner.m_drafts.TryGetValue(context.assetID, out ShaderDocument? draft))
            {
                return;
            }
            string recovery = owner.RecoveryPath(draft.id);
            if (File.Exists(recovery))
            {
                File.Delete(recovery);
            }
            ClearNodeDiagnostics(draft);
            owner.m_graphs.CloseDocument(draft.id);
            owner.m_drafts.Remove(draft.id);
        }
    }

    private sealed class RecoveryData : ISerializable
    {
        /// <summary>
        /// Gets or sets the persistent asset identity.
        /// </summary>
        [SerializableProperty]
        public Guid assetId { get; set; }

        /// <summary>
        /// Gets or sets the diagnostic source path.
        /// </summary>
        [SerializableProperty]
        public string path { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the expected disk source fingerprint.
        /// </summary>
        [SerializableProperty]
        public string hash { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the complete neutral unsaved graph.
        /// </summary>
        [SerializableProperty]
        public byte[] graph { get; set; } = [];
    }
}
