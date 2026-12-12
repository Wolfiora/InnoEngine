using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Adapts an asset draft owner to the Editor's shared text editing contract.
/// </summary>
public abstract class AssetTextDocuments : EditorModule, IEditorTextDocumentProvider
{
    private static readonly UTF8Encoding UTF8 = new(false, true);

    private readonly IEditorInteractionHost m_interactions;
    private readonly string m_editAction;

    /// <summary>
    /// Creates the source provider without opening or reading a document.
    /// </summary>
    /// <param name="assets">
    /// The catalog and mounted source owner.
    /// </param>
    /// <param name="serialization">
    /// The shared History payload serializer.
    /// </param>
    /// <param name="interactions">
    /// The workspace that owns document lifetime and History.
    /// </param>
    /// <param name="providerID">
    /// The unique document provider identifier.
    /// </param>
    /// <param name="historyKind">
    /// The neutral History protocol registered by this feature.
    /// </param>
    /// <param name="extension">
    /// The mounted source extension including its leading dot.
    /// </param>
    /// <param name="label">
    /// The display name for the source kind.
    /// </param>
    /// <param name="editAction">
    /// The transactional Editor action registered by this feature.
    /// </param>
    protected AssetTextDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions,
        string providerID,
        string historyKind,
        string extension,
        string label,
        string editAction
    ) : this(assets, serialization, interactions, providerID, historyKind, [extension], label, editAction) {}

    /// <summary>
    /// Creates one source and history provider for a family of explicitly registered extensions.
    /// </summary>
    /// <param name="assets">
    /// The catalog and mounted source owner.
    /// </param>
    /// <param name="serialization">
    /// The shared History payload serializer.
    /// </param>
    /// <param name="interactions">
    /// The workspace that owns document lifetime and History.
    /// </param>
    /// <param name="providerID">
    /// The unique document provider identifier.
    /// </param>
    /// <param name="historyKind">
    /// The neutral History protocol registered by this feature.
    /// </param>
    /// <param name="extensions">
    /// The mounted source extensions, each including its leading dot.
    /// </param>
    /// <param name="label">
    /// The display name for the source kind.
    /// </param>
    /// <param name="editAction">
    /// The transactional Editor action registered by this feature.
    /// </param>
    protected AssetTextDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        IEditorInteractionHost interactions,
        string providerID,
        string historyKind,
        IReadOnlyList<string> extensions,
        string label,
        string editAction
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(editAction);

        m_interactions = interactions;
        m_editAction = editAction;
        this.providerID = providerID;
        this.drafts = new AssetDraftDocuments<string>(
            assets,
            serialization,
            interactions,
            providerID,
            historyKind,
            extensions,
            label,
            static bytes => UTF8.GetString(bytes),
            static text => UTF8.GetBytes(text)
        );
    }

    /// <inheritdoc/>
    public string providerID { get; }

    /// <summary>
    /// Gets the source feature's existing writable draft store.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<string> drafts { get; }

    /// <inheritdoc/>
    public bool TryRead(
        EditorDocumentContext document,
        [NotNullWhen(true)] out EditorTextSnapshot? snapshot
    ) {
        ArgumentNullException.ThrowIfNull(document);
        snapshot = null;
        if (!Owns(document)) return false;

        AssetDraftDocuments<string>.Draft draft = drafts.GetDraft(document.assetID);
        string message = draft.error;
        string language = string.Empty;
        try
        {
            language = ReadLanguage(draft.path);
        }
        catch (Exception exception) when ((exception is InvalidDataException
                                           or NotSupportedException or IOException or UnauthorizedAccessException)
                                          && RetirementPendingException.Find(exception) is null
        )
        {
            message = message.Length == 0 ? exception.Message : $"{message} · {exception.Message}";
        }

        snapshot = new EditorTextSnapshot(
            document.documentID,
            draft.revision,
            language,
            draft.path.ToString(),
            drafts.Read(draft.id),
            draft.readOnly,
            draft.isDirty,
            message
        );
        return true;
    }

    /// <inheritdoc/>
    public EditorActionRequest? CreateEdit(
        EditorTextSnapshot snapshot,
        string text
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(text);

        EditorDocumentContext? document = m_interactions.documents.documents.FirstOrDefault(
            candidate => candidate.documentID == snapshot.documentID
        );
        if (document is null || !Owns(document) || drafts.GetDraft(document.assetID).readOnly)
        {
            return null;
        }

        var edit = new AssetDraftEdit
        {
            entries = [drafts.CaptureAssignment(document.assetID, text, snapshot.revision)]
        };
        return m_interactions.CreateRequest(m_editAction, edit);
    }

    /// <summary>
    /// Gets the registered language identifier from the owning source configuration.
    /// </summary>
    /// <param name="path">
    /// The mounted source path.
    /// </param>
    /// <returns>
    /// A registered language ID, or an empty value for plain text.
    /// </returns>
    protected abstract string ReadLanguage(AssetPath path);

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => drafts.Start();

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => drafts.Update();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => drafts.Dispose();

    private bool Owns(EditorDocumentContext document) => document.isProviderAvailable && document.providerID == providerID;
}
