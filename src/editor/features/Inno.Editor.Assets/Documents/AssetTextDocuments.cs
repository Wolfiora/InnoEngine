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

    private IEditorInteractionHost m_interactions = null!;

    /// <inheritdoc/>
    public string providerID { get; private set; } = null!;

    /// <summary>
    /// Gets the source feature's existing writable draft store.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<string> drafts { get; private set; } = null!;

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

        var edit = new EditorTextBatch
        {
            entries = [new EditorTextAssignment { documentID = document.documentID, revision = snapshot.revision, text = text }]
        };
        return m_interactions.CreateRequest(EditorDocumentActionIDs.EDIT_TEXT, edit);
    }

    /// <inheritdoc/>
    public EditorActionResult ApplyText(EditorActionArgumentContext<EditorTextBatch> context)
    {
        List<AssetDraftAssignment> assignments = [];
        foreach (EditorTextAssignment entry in context.argument.entries)
        {
            EditorDocumentContext? document = m_interactions.documents.documents.FirstOrDefault(
                candidate => candidate.documentID == entry.documentID
            );
            if (document is null || !Owns(document) || entry.text is null)
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Supply text for open drafts of one provider.");
            }
            assignments.Add(drafts.CaptureAssignment(document.assetID, entry.text, entry.revision));
        }
        return drafts.ApplyEdit(
            new AssetDraftEdit { entries = assignments.ToArray() },
            context.operationID == Guid.Empty ? null : $"gesture:{context.operationID:N}",
            context.cancellationToken
        );
    }

    /// <summary>
    /// Initializes the draft store during startup before exposing the provider.
    /// </summary>
    /// <param name="context">
    /// The current editor workspace.
    /// </param>
    /// <param name="providerID">
    /// The unique document provider identifier.
    /// </param>
    /// <param name="historyKind">
    /// The neutral History protocol registered by this feature.
    /// </param>
    /// <param name="extensions">
    /// The supported source extensions including their leading dots.
    /// </param>
    /// <param name="label">
    /// The display name for the source kind.
    /// </param>
    protected void StartDocuments(
        EditorContext context,
        string providerID,
        string historyKind,
        IReadOnlyList<string> extensions,
        string label
    ) {
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_interactions = interactions;
        this.providerID = providerID;
        drafts = new AssetDraftDocuments<string>(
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
        drafts.Start();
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
    protected override void OnUpdate(EditorContext context) => drafts.Update();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => drafts.Dispose();

    private bool Owns(EditorDocumentContext document) => document.isProviderAvailable && document.providerID == providerID;
}
