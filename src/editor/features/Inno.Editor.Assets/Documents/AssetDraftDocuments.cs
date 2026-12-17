using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

/// <summary>
/// Owns detached asset drafts with shared document, History, recovery and explicit-save semantics.
/// </summary>
/// <typeparam name="TAsset">
/// Detached source value edited by the consuming feature.
/// </typeparam>
public sealed class AssetDraftDocuments<TAsset> : IDisposable
    where TAsset : class
{
    private readonly AtomicFile m_atomicFile = new();
    private readonly Dictionary<Guid, Draft> m_drafts = [];
    private readonly HashSet<AssetPath> m_imports = [];
    private readonly SerializationRegistry m_serialization;
    private readonly AssetSourceStore m_sources;
    private readonly Func<byte[], TAsset> m_decode;
    private readonly Func<TAsset, byte[]> m_encode;
    private readonly AssetPipeline m_assets;
    private readonly IEditorInteractionHost m_interactions;
    private readonly string m_providerID;
    private readonly string m_historyKind;
    private readonly string[] m_extensions;
    private readonly Func<string, bool>? m_acceptSource;
    private readonly string m_label;
    private IDisposable? m_provider;
    private long m_sourceRevision = -1;

    /// <summary>
    /// Creates a feature-owned draft store; call Start after document services become available.
    /// </summary>
    /// <param name="assets">
    /// Owner of source identities, serialization and import.
    /// </param>
    /// <param name="serialization">
    /// Host registry for neutral History and recovery records.
    /// </param>
    /// <param name="interactions">
    /// Shared documents and History services.
    /// </param>
    /// <param name="providerID">
    /// Stable unique document provider identifier.
    /// </param>
    /// <param name="historyKind">
    /// Stable protocol handled by the feature's registered History handler.
    /// </param>
    /// <param name="extension">
    /// Source extension including its leading dot.
    /// </param>
    /// <param name="label">
    /// Human-readable singular asset kind.
    /// </param>
    /// <param name="decode">
    /// Decodes caller-owned source bytes into a detached draft value.
    /// </param>
    /// <param name="encode">
    /// Encodes a detached draft into independently owned source bytes.
    /// </param>
    public AssetDraftDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions,
        string providerID,
        string historyKind,
        string extension,
        string label,
        Func<byte[], TAsset> decode,
        Func<TAsset, byte[]> encode
    ) : this(assets, serialization, interactions, providerID, historyKind, [extension], label, decode, encode) {}

    internal AssetDraftDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions,
        string providerID,
        string historyKind,
        IReadOnlyList<string> extensions,
        string label,
        Func<byte[], TAsset> decode,
        Func<TAsset, byte[]> encode,
        Func<string, bool>? acceptSource = null
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(encode);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerID);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(extensions);
        if (extensions.Count == 0 || extensions.Any(static extension => (
            string.IsNullOrWhiteSpace(extension) || !extension.StartsWith('.') || extension.IndexOfAny(['/', '\\']) >= 0
        ))) {
            throw new ArgumentException("At least one native file extension is required.", nameof(extensions));
        }
        if (providerID is "." or ".." || providerID.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            throw new ArgumentException("The provider identifier must be a safe single directory name.", nameof(providerID));
        }
        m_assets = assets;
        m_interactions = interactions;
        m_serialization = serialization;
        m_sources = m_assets.CreateSourceStore();
        m_decode = decode;
        m_encode = encode;
        m_providerID = providerID;
        m_historyKind = historyKind;
        m_extensions = [.. extensions];
        m_acceptSource = acceptSource;
        m_label = label;
    }

    /// <summary>
    /// Gets host-owned neutral presentation state for an open document.
    /// </summary>
    /// <param name="assetID">
    /// Persistent source identity.
    /// </param>
    /// <returns>
    /// Read-only presentation state; it contains no live asset or extension objects.
    /// </returns>
    public Draft GetDraft(Guid assetID) => m_drafts[assetID];

    /// <summary>
    /// Copies the open draft's native bytes and revision for an explicit edit batch on the workspace thread.
    /// </summary>
    /// <param name="assetID">
    /// Persistent source identity.
    /// </param>
    /// <returns>
    /// A caller-owned assignment invalidated by edits, history transitions or closing the document.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The source is not open in this provider.
    /// </exception>
    public AssetDraftAssignment CaptureDraft(Guid assetID)
    {
        Draft draft = RequireOpen(assetID);
        return new AssetDraftAssignment
        {
            assetID = assetID,
            documentID = draft.documentID,
            revision = draft.revision,
            data = draft.bytes.ToArray()
        };
    }

    /// <summary>
    /// Opens a native asset source in the shared document service without revealing a second Inspector.
    /// </summary>
    /// <param name="path">
    /// Source path, including sources with failed imports.
    /// </param>
    /// <returns>
    /// The persistent asset identity used for subsequent draft operations.
    /// </returns>
    public Guid Open(AssetPath path)
    {
        if (!OwnsPath(path.localPath))
        {
            throw new ArgumentException("The source extension does not belong to this document provider.", nameof(path));
        }
        if (!m_assets.TryGetInfo(path, out AssetInfo? info) || info is null)
        {
            throw new IOException("The asset identity is unavailable.");
        }
        m_interactions.documents.Open(path.ToString(), info.persistentID);
        return info.persistentID;
    }

    /// <summary>
    /// Reads a detached current-generation value; callers must never mutate its referenced canonical assets.
    /// </summary>
    /// <param name="assetID">
    /// Open asset identity.
    /// </param>
    /// <returns>
    /// A detached editable asset whose changes have not been published.
    /// </returns>
    public TAsset Read(Guid assetID) => m_decode(m_drafts[assetID].bytes.ToArray());

    /// <summary>
    /// Encodes a detached candidate without changing its document, source file or history.
    /// </summary>
    /// <param name="assetID">
    /// The open source owned by this provider.
    /// </param>
    /// <param name="candidate">
    /// Borrowed candidate to copy through the ordinary native source encoder.
    /// </param>
    /// <param name="revision">
    /// The draft revision observed before editing the candidate; execution rejects a later revision.
    /// </param>
    /// <returns>
    /// An independently owned neutral assignment. Use on the workspace owner thread.
    /// </returns>
    public AssetDraftAssignment CaptureAssignment(
        Guid assetID,
        TAsset candidate,
        Guid revision
    ) {
        ArgumentNullException.ThrowIfNull(candidate);
        Draft draft = m_drafts[assetID];
        return new AssetDraftAssignment
        {
            assetID = assetID,
            documentID = draft.documentID,
            revision = revision,
            data = m_encode(candidate)
        };
    }

    /// <summary>
    /// Applies one explicit batch on behalf of the owning feature's action.
    /// </summary>
    /// <param name="edit">
    /// Copied candidates for currently open sources of this native type.
    /// </param>
    /// <param name="mergeKey">
    /// The caller-owned continuous edit boundary, or null for a discrete action.
    /// </param>
    /// <param name="cancellationToken">
    /// Checked before decoding each candidate and before each publication step.
    /// </param>
    /// <returns>
    /// Success or an explicit input, ownership, availability or revision rejection. Decoder and history
    /// failures propagate to the action's diagnostic boundary; no source files are saved by this method.
    /// </returns>
    public EditorActionResult ApplyEdit(
        AssetDraftEdit edit,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(edit);
        if (edit.entries is null || edit.entries.Length == 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "An edit requires at least one draft assignment.");
        }
        var prepared = new Dictionary<Guid, byte[]>();
        foreach (AssetDraftAssignment assignment in edit.entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!m_drafts.TryGetValue(assignment.assetID, out Draft? draft) || draft.documentID != assignment.documentID)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.TargetUnavailable,
                    "The source draft is no longer open in this owner."
                );
            }
            if (draft.readOnly)
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.Unavailable,
                    "Copy this installed asset to the project before editing."
                );
            }
            if (draft.revision != assignment.revision)
            {
                return EditorActionResult.Failure(EditorActionStatus.Conflict, "The source draft changed after this candidate was read.");
            }
            if (assignment.data is null || prepared.ContainsKey(assignment.assetID))
            {
                return EditorActionResult.Failure(
                    EditorActionStatus.InvalidArguments,
                    "Draft assignments require data and distinct sources."
                );
            }
            TAsset candidate = m_decode(assignment.data.ToArray());
            prepared.Add(assignment.assetID, m_encode(candidate));
        }
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Edit " + m_label + " Selection");
        foreach ((Guid id, byte[] data) in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RecordReplace(m_drafts[id], data, mergeKey);
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }

    /// <summary>
    /// Combines adjacent samples of the same document and gesture without retaining live assets.
    /// </summary>
    /// <param name="older">
    /// The preceding owned record.
    /// </param>
    /// <param name="newer">
    /// The subsequent owned record.
    /// </param>
    /// <param name="merged">
    /// Receives a new independent payload when the records form a contiguous edit.
    /// </param>
    /// <returns>
    /// True when both records describe the same continuous value change.
    /// </returns>
    public bool TryMergeHistory(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        merged = null;
        if (older.kind != m_historyKind || newer.kind != m_historyKind || older.mergeKey is null || older.mergeKey != newer.mergeKey)
        {
            return false;
        }
        ChangeData first = m_serialization.Deserialize<ChangeData>(older.payload.ReadBytes());
        ChangeData last = m_serialization.Deserialize<ChangeData>(newer.payload.ReadBytes());
        if (first.assetId != last.assetId || !first.after.AsSpan().SequenceEqual(last.before))
        {
            return false;
        }
        var combined = new ChangeData
        {
            assetId = first.assetId,
            before = first.before,
            after = last.after
        };
        merged = new EditorHistoryChange(
            m_historyKind,
            EditorHistoryPayload.FromBytes(m_serialization.Serialize(combined)),
            older.mergeKey
        );
        return true;
    }

    /// <summary>
    /// Validates the serialized record without requiring its asset draft to be open.
    /// </summary>
    /// <param name="change">
    /// Borrowed neutral data owned by History.
    /// </param>
    /// <remarks>
    /// Runs on the editor owner thread and retains no decoded data. Invalid payloads throw before batch execution.
    /// </remarks>
    public void ValidateHistoryPayload(EditorHistoryChange change)
        => _ = m_serialization.Deserialize<ChangeData>(change.payload.ReadBytes());

    /// <summary>
    /// Validates a feature's neutral History record without changing the draft.
    /// </summary>
    /// <param name="change">
    /// Record owned by the shared History service.
    /// </param>
    /// <param name="direction">
    /// Requested traversal direction.
    /// </param>
    public void ValidateHistory(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        ChangeData data = m_serialization.Deserialize<ChangeData>(change.payload.ReadBytes());
        if (!m_drafts.ContainsKey(data.assetId))
        {
            throw new InvalidOperationException("Reopen the asset document to use its history.");
        }
    }

    /// <summary>
    /// Applies a previously validated neutral record; failed recovery leaves the draft unchanged.
    /// </summary>
    /// <param name="change">
    /// Record owned by the shared History service.
    /// </param>
    /// <param name="direction">
    /// Requested traversal direction.
    /// </param>
    public void ApplyHistory(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        (Draft draft, ChangeData data) = ResolveHistory(change, direction);
        draft.bytes = direction == EditorHistoryDirection.Undo ? data.before : data.after;
        Changed(draft);
    }

    /// <summary>
    /// Registers the feature provider with the shared document ownership service.
    /// </summary>
    public void Start()
    {
        if (m_provider is not null)
        {
            throw new InvalidOperationException("This draft provider is already started.");
        }
        m_provider = m_interactions.documents.RegisterProvider(new Provider(this));
    }

    /// <summary>
    /// Imports explicit saves and reconciles source changes without owning UI gesture lifetimes.
    /// </summary>
    public void Update()
    {
        foreach (AssetPath path in m_imports.ToArray())
        {
            m_imports.Remove(path);
            try
            {
                if (!m_assets.Import(path))
                {
                    string diagnostics = m_assets.TryGetInfo(path, out AssetInfo? info)
                                         && info is not null
                                         ? string.Join("\n", info.diagnostics)
                                         : "The asset importer did not publish this asset.";
                    foreach (Draft draft in m_drafts.Values.Where(value => value.path == path))
                    {
                        draft.error = "Saved; import failed: " + diagnostics;
                    }
                }
            }
            catch (Exception error) when (Recoverable(error))
            {
                foreach (Draft draft in m_drafts.Values.Where(value => value.path == path))
                {
                    draft.error = "Saved; import failed: " + error.Message;
                }
            }
        }

        if (m_sourceRevision != m_assets.revision)
        {
            foreach (Draft draft in m_drafts.Values)
            {
                SynchronizeSource(draft);
            }
            m_sourceRevision = m_assets.revision;
        }
    }

    /// <summary>
    /// Preserves unsaved recovery and unregisters the current feature provider.
    /// </summary>
    public void Dispose()
    {
        foreach (Draft draft in m_drafts.Values)
        {
            if (draft.isDirty)
            {
                Changed(draft);
            }
        }

        m_provider?.Dispose();
        m_provider = null;
    }

    internal Draft RequireOpen(Guid assetID)
        => m_drafts.TryGetValue(assetID, out Draft? draft)
           ? draft
           : throw new InvalidOperationException($"Open the {m_label} document before querying its draft.");

    private void RecordReplace(
        Draft draft,
        byte[] next,
        string? mergeKey = null
    ) {
        byte[] before = draft.bytes;
        if (before.AsSpan().SequenceEqual(next))
        {
            return;
        }
        var payload = new ChangeData
        {
            assetId = draft.id,
            before = before,
            after = next
        };
        var change = new EditorHistoryChange(
            m_historyKind,
            EditorHistoryPayload.FromBytes(m_serialization.Serialize(payload)),
            mergeKey
        );
        draft.bytes = next;
        try
        {
            Changed(draft);
            m_interactions.history.RecordApplied("Edit " + m_label, change);
        }
        catch
        {
            change.Dispose();
            draft.bytes = before;
            Changed(draft);
            throw;
        }
    }

    private (Draft, ChangeData) ResolveHistory(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        ChangeData data = m_serialization.Deserialize<ChangeData>(change.payload.ReadBytes());
        if (!m_drafts.TryGetValue(data.assetId, out Draft? draft))
        {
            throw new InvalidOperationException("Reopen the asset document to use its history.");
        }
        byte[] expected = direction == EditorHistoryDirection.Undo ? data.after : data.before;
        if (!draft.bytes.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException("The asset draft changed outside this history entry.");
        }
        return (draft, data);
    }

    private void Changed(Draft draft)
    {
        draft.revision = Guid.NewGuid();
        m_interactions.documents.SetDirty(draft.documentID, draft.isDirty);
        try
        {
            if (!draft.isDirty)
            {
                DeleteRecovery(draft.id);
                return;
            }

            m_atomicFile.WriteAllBytes(
                RecoveryPath(draft.id),
                m_serialization.Serialize(
                    new Recovery { assetId = draft.id, hash = draft.hash, baseline = draft.baseline, bytes = draft.bytes }
                )
            );
            if (draft.error.StartsWith("Recovery write failed:", StringComparison.Ordinal))
            {
                draft.error = string.Empty;
            }
        }
        catch (Exception error) when (Recoverable(error))
        {
            draft.error = "Recovery write failed: " + error.Message + " · The current draft and Undo history remain in memory. Save or retry before closing the editor.";
        }
    }

    private bool Save(Draft draft)
    {
        try
        {
            RefreshPath(draft);
            draft.hash = m_sources.Save(draft.path, draft.bytes, draft.hash);
            draft.baseline = draft.bytes;
            draft.error = string.Empty;
            m_imports.Add(draft.path);
            DeleteRecovery(draft.id);
            return true;
        }
        catch (Exception error) when (Recoverable(error))
        {
            draft.error = error.Message;
            return false;
        }
    }

    private bool Revert(Draft draft)
    {
        try
        {
            RefreshPath(draft);
            AssetSourceSnapshot source = m_sources.Read(draft.path);
            RecordReplace(draft, source.bytes);
            draft.hash = source.contentHash;
            draft.baseline = draft.bytes;
            draft.readOnly = source.isReadOnly;
            draft.error = string.Empty;
            DeleteRecovery(draft.id);
            return true;
        }
        catch (Exception error) when (Recoverable(error))
        {
            draft.error = error.Message;
            return false;
        }
    }

    private void RefreshPath(Draft draft)
    {
        if (!m_assets.TryGetInfo(draft.id, out AssetInfo? info) || info is null || info.status == AssetImportStatus.Missing)
        {
            throw new IOException("Asset source is missing. Draft and history are retained.");
        }
        draft.path = info.assetPath;
        m_interactions.documents.UpdateAssetPath(draft.documentID, draft.path.ToString());
    }

    private void Open(EditorDocumentContext document)
    {
        if (m_drafts.ContainsKey(document.assetID))
        {
            return;
        }
        AssetPath path = AssetPath.Parse(document.assetPath);
        if (m_assets.TryGetInfo(document.assetID, out AssetInfo? info) && info is not null)
        {
            path = info.assetPath;
        }
        Recovery? recovery = File.Exists(RecoveryPath(document.assetID))
                             ? m_serialization.Deserialize<Recovery>(File.ReadAllBytes(RecoveryPath(document.assetID)))
                             : null;
        if (recovery is not null && recovery.assetId != document.assetID)
        {
            throw new InvalidDataException("Asset recovery identity does not match its document.");
        }
        AssetSourceSnapshot? source = null;
        try
        {
            source = m_sources.Read(path);
        }
        catch (Exception error) when (recovery is not null && Recoverable(error))
        {
        }

        var draft = new Draft(
            document.assetID,
            document.documentID,
            path,
            recovery?.bytes ?? source!.bytes,
            recovery?.baseline ?? source!.bytes,
            recovery?.hash ?? source!.contentHash,
            source?.isReadOnly ?? true
        );
        if (recovery is not null && source?.contentHash != recovery.hash)
        {
            draft.error = "Source changed externally. Recovery retained; resolve or Revert explicitly.";
        }
        m_drafts.Add(draft.id, draft);
        if (draft.isDirty)
        {
            m_interactions.documents.SetDirty(draft.documentID);
        }
    }

    private void SynchronizeSource(Draft draft)
    {
        try
        {
            RefreshPath(draft);
            AssetSourceSnapshot source = m_sources.Read(draft.path);
            draft.readOnly = source.isReadOnly;
            if (draft.hash == source.contentHash)
            {
                return;
            }
            if (draft.isDirty)
            {
                draft.error = "Source changed externally. Your draft is retained; Revert reloads it without overwriting the external edit.";
                return;
            }

            draft.bytes = source.bytes;
            draft.baseline = source.bytes;
            draft.hash = source.contentHash;
            draft.error = string.Empty;
            Changed(draft);
        }
        catch (Exception error) when (Recoverable(error))
        {
            draft.error = error.Message;
        }
    }

    private string RecoveryPath(Guid id)
        => Path.Combine(m_assets.libraryRoot, "Editor", "AssetDrafts", m_providerID, id.ToString("N") + ".inno");

    private void DeleteRecovery(Guid id)
    {
        string path = RecoveryPath(id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private bool OwnsPath(string path)
        => Array.Exists(m_extensions, extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
           || m_acceptSource?.Invoke(path) == true;

    private static bool Recoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && RetirementPendingException.Find(error) is null;

    private sealed class Provider(AssetDraftDocuments<TAsset> owner) : EditorDocumentProvider
    {
        /// <inheritdoc/>
        public override bool supportsRevert => true;

        /// <summary>
        /// Gets the stable identity used to reference this value across subsystem boundaries.
        /// </summary>
        public override string id => owner.m_providerID;

        /// <summary>
        /// Checks whether this document handler supports the selected asset.
        /// </summary>
        /// <param name="assetPath">
        /// The asset path text validated by the can open operation.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the documented condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        public override bool CanOpen(string assetPath) => owner.OwnsPath(assetPath);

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
        public override bool Revert(EditorDocumentContext context) => owner.Revert(owner.m_drafts[context.assetID]);

        /// <summary>
        /// Closes the active resource and releases its operation-scoped state.
        /// </summary>
        /// <param name="context">
        /// The operation scope that provides state, services, and ownership boundaries.
        /// </param>
        public override void Close(EditorDocumentContext context)
        {
            owner.DeleteRecovery(context.assetID);
            owner.m_drafts.Remove(context.assetID);
        }
    }

    /// <summary>
    /// Contains neutral draft status; only the owning store can change it.
    /// </summary>
    public sealed class Draft
    {
        internal byte[] bytes;
        internal byte[] baseline;
        internal string hash;

        internal Draft(
            Guid id,
            Guid documentID,
            AssetPath path,
            byte[] bytes,
            byte[] baseline,
            string hash,
            bool readOnly
        ) {
            this.id = id;
            this.documentID = documentID;
            this.path = path;
            this.bytes = bytes;
            this.baseline = baseline;
            this.hash = hash;
            this.readOnly = readOnly;
        }

        /// <summary>
        /// Gets the persistent source identity.
        /// </summary>
        public Guid id { get; }

        /// <summary>
        /// Gets the shared document identity used for Save/Revert and close confirmation.
        /// </summary>
        public Guid documentID { get; }

        /// <summary>
        /// Gets the opaque current revision. A new document lifetime, publication or history transition invalidates prior tokens.
        /// </summary>
        public Guid revision { get; internal set; } = Guid.NewGuid();

        /// <summary>
        /// Gets the current resolved source path.
        /// </summary>
        public AssetPath path { get; internal set; }

        /// <summary>
        /// Gets whether this source is installed read-only content.
        /// </summary>
        public bool readOnly { get; internal set; }

        /// <summary>
        /// Gets the latest source, save or import diagnostic.
        /// </summary>
        public string error { get; internal set; } = string.Empty;

        /// <summary>
        /// Gets whether detached bytes differ from the saved baseline.
        /// </summary>
        public bool isDirty => !bytes.AsSpan().SequenceEqual(baseline);
    }

    private sealed class Recovery : ISerializable
    {
        [SerializableProperty]
        internal Guid assetId { get; set; }

        [SerializableProperty]
        internal string hash { get; set; } = string.Empty;

        [SerializableProperty]
        internal byte[] baseline { get; set; } = [];

        [SerializableProperty]
        internal byte[] bytes { get; set; } = [];
    }

    private sealed class ChangeData : ISerializable
    {
        [SerializableProperty]
        internal Guid assetId { get; set; }

        [SerializableProperty]
        internal byte[] before { get; set; } = [];

        [SerializableProperty]
        internal byte[] after { get; set; } = [];
    }
}
