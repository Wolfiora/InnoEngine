using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.References;

namespace Inno.Editor.Graph;

/// <summary>
/// Owns active neutral graph document sessions resolved by reload-safe Editor History.
/// </summary>
[EditorModule("graph.documents", order = 150)]
public sealed class GraphEditorModule : EditorModule, IEditorReloadParticipant
{
    private const int DOCUMENT_CAPACITY = 128;
    private readonly GraphHistoryDocumentCodec m_graphHistoryDocumentCodec = new();
    private GraphDocumentStore m_store = null!;
    private EditorReloadCoordinator m_reloads = default!;
    private SerializationRegistry m_serialization = default!;
    private IDisposable? m_registration;

    /// <summary>
    /// Opens or joins an active graph document session.
    /// </summary>
    /// <param name="documentID">
    /// Persistent document identity; use the Asset identity for asset-backed graphs.
    /// </param>
    /// <param name="document">
    /// Mutable neutral document owned by the current asset generation.
    /// </param>
    /// <param name="history">
    /// Shared editor history used for every data mutation.
    /// </param>
    /// <returns>
    /// A presentation-independent document controller.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The bounded document owner is full.
    /// </exception>
    public GraphDocumentController OpenDocument(
        Guid documentID,
        GraphDocument document,
        IEditorHistory history
    ) {
        if (documentID == Guid.Empty)
        {
            throw new ArgumentException("A graph document requires a persistent identity.", nameof(documentID));
        }
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(history);
        GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(documentID);
        if (session is null)
        {
            if (m_store.documents.Count >= DOCUMENT_CAPACITY)
            {
                throw new InvalidOperationException("Graph document capacity has been reached; close unused documents explicitly.");
            }
            byte[] baseline = m_graphHistoryDocumentCodec.Encode(document, m_serialization);
            session = new GraphDocumentSession(document, baseline);
            m_store.identities.Register(session, documentID);
            m_store.documents.Add(documentID);
            m_store.sessions.Add(session);
        }
        // Reattaching presentation joins the existing authoring state, including unsaved Missing nodes.
        return new GraphDocumentController(session, history, m_serialization);
    }

    /// <summary>
    /// Closes a document explicitly; its neutral History entries remain unavailable until the identity is reopened.
    /// </summary>
    /// <param name="documentID">
    /// The persistent document identity to release.
    /// </param>
    /// <returns>
    /// True when a live document was closed.
    /// </returns>
    public bool CloseDocument(Guid documentID)
    {
        GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(documentID);
        if (session is null)
        {
            return false;
        }
        m_store.identities.Unregister(session);
        m_store.documents.Remove(documentID);
        m_store.sessions.Remove(session);
        return true;
    }

    /// <summary>
    /// Resolves an already open document without replacing its authored contents.
    /// </summary>
    /// <param name="documentID">
    /// The persistent document identity.
    /// </param>
    /// <param name="history">
    /// The shared history owner for the returned controller.
    /// </param>
    /// <param name="controller">
    /// The joined controller, or null when the document is closed.
    /// </param>
    /// <returns>
    /// True when the document is still owned by this module.
    /// </returns>
    public bool TryOpenDocument(
        Guid documentID,
        IEditorHistory history,
        out GraphDocumentController? controller
    ) {
        ArgumentNullException.ThrowIfNull(history);
        GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(documentID);
        controller = session is null ? null : new GraphDocumentController(session, history, m_serialization);
        return controller is not null;
    }

    /// <summary>
    /// Marks a temporarily Missing source without discarding its graph or advancing its History stack.
    /// </summary>
    /// <param name="documentID">
    /// The persistent identity of an open document.
    /// </param>
    /// <param name="available">
    /// Whether its source can be resolved in the current generation.
    /// </param>
    public void SetAvailability(
        Guid documentID,
        bool available
    ) {
        GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(documentID);
        session?.available = available;
    }

    /// <summary>
    /// Rebinds an active session to a newly imported current-generation document.
    /// </summary>
    /// <param name="documentID">
    /// Stable document identity.
    /// </param>
    /// <param name="document">
    /// New current-generation document instance.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the document has no active session.
    /// </exception>
    public void RebindDocument(
        Guid documentID,
        GraphDocument document
    ) {
        if (documentID == Guid.Empty)
        {
            throw new ArgumentException("A graph document requires a persistent identity.", nameof(documentID));
        }
        ArgumentNullException.ThrowIfNull(document);
        GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(documentID);
        if (session is null)
        {
            throw new InvalidOperationException($"Graph document '{documentID}' is not open.");
        }

        if (!session.isDirty)
        {
            session.savedContent = m_graphHistoryDocumentCodec.Encode(document, m_serialization);
            session.document = document;
            session.revision++;
        }
        session.available = true;
    }

    IGenerationChange IEditorReloadParticipant.Capture(AssemblyReloadContext context)
        => new ReferenceRecoveryTransaction(ReferenceCatalog.empty, [], [new Recovery(this)]);

    void IEditorReloadParticipant.RefreshDiagnostics() {}

    internal SerializationRegistry serialization => m_serialization;

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        EditorReloadCoordinator reloads = context.services.Get<EditorReloadCoordinator>();
        m_serialization = serialization;
        m_reloads = reloads;
        m_store = context.services.Get<GraphDocumentStore>();
        m_registration = m_reloads.Register(this);
        m_store.attachments++;
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        if (m_registration is null)
        {
            return;
        }
        m_registration.Dispose();
        m_registration = null;
        m_store.attachments--;
        if (m_store.attachments != 0)
        {
            return;
        }
        foreach (Guid id in m_store.documents)
        {
            GraphDocumentSession? session = m_store.identities.Get<GraphDocumentSession>(id);
            if (session is not null)
            {
                m_store.identities.Unregister(session);
            }
        }
        m_store.documents.Clear();
        m_store.sessions.Clear();
    }

    internal bool TryResolve(
        Guid documentID,
        out GraphDocumentSession? session
    ) {
        session = m_store.identities.Get<GraphDocumentSession>(documentID);
        return session is not null && session.available;
    }

    private sealed class Recovery(GraphEditorModule owner) : IReferenceRecoveryParticipant
    {
        private readonly GraphDocumentCodec m_graphCodec = new();
        private readonly Dictionary<Guid, State> m_previous = [];
        private readonly Dictionary<Guid, GraphDocument> m_candidate = [];

        /// <summary>
        /// Prepares candidate state without changing the active generation.
        /// </summary>
        public void PrepareForActivation()
        {
            foreach (Guid id in owner.m_store.documents)
            {
                GraphDocumentSession session = owner.m_store.identities.Get<GraphDocumentSession>(id)!;
                m_previous.Add(
                    id,
                    new State(
                        m_graphCodec.Encode(session.document, owner.m_serialization),
                        session.savedContent,
                        session.revision,
                        session.isDirty,
                        session.available
                    )
                );
            }
        }

        /// <summary>
        /// Applies the prepared state at the caller-controlled commit point.
        /// </summary>
        public void Apply()
        {
            foreach ((Guid id, State state) in m_previous)
            {
                m_candidate.Add(id, m_graphCodec.Decode(state.bytes, owner.m_serialization));
            }
            foreach ((Guid id, GraphDocument document) in m_candidate)
            {
                owner.m_store.identities.Get<GraphDocumentSession>(id)!.document = document;
            }
        }

        /// <summary>
        /// Rejects any recovery that changes captured nodes, edges, properties or order.
        /// </summary>
        /// <param name="changes">
        /// Resolved object-slot changes; graph semantic records are validated from their neutral bytes.
        /// </param>
        public void Validate(IReadOnlyList<ReferenceRecoveryChange> changes)
        {
            foreach ((Guid id, State state) in m_previous)
            {
                if (!state.bytes.AsSpan().SequenceEqual(
                    m_graphCodec.Encode(
                        owner.m_store.identities.Get<GraphDocumentSession>(id)!.document,
                        owner.m_serialization
                    )
                )) {
                    throw new InvalidOperationException("Graph recovery changed neutral authored content.");
                }
            }
        }

        /// <summary>
        /// Completes the committed operation and releases temporary state.
        /// </summary>
        public void Complete()
        {
            m_previous.Clear();
            m_candidate.Clear();
        }

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RollbackStructure() => m_candidate.Clear();

        /// <summary>
        /// Restores the state that existed before candidate activation began.
        /// </summary>
        public void RestorePreviousState()
        {
            foreach ((Guid id, State state) in m_previous)
            {
                GraphDocumentSession session = owner.m_store.identities.Get<GraphDocumentSession>(id)
                    ?? throw new InvalidOperationException("A captured Graph identity disappeared during recovery.");
                session.document = m_graphCodec.Decode(state.bytes, owner.m_serialization);
                session.savedContent = state.savedContent;
                session.revision = state.revision;
                session.isDirty = state.dirty;
                session.available = state.available;
            }
            Complete();
        }

        private sealed record State(
            byte[] bytes,
            ReadOnlyMemory<byte> savedContent,
            ulong revision,
            bool dirty,
            bool available
        );
    }
}
