using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Animation;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scripting.Api;

namespace Inno.Editor.Animation;

/// <summary>
/// Owns editable animation drafts in the workspace's document and history services.
/// </summary>
[EditorModule("animation.documents", order = 170)]
public sealed partial class AnimationDocuments : EditorModule
{
    /// <summary>
    /// Gets the provider identity used by open animation documents.
    /// </summary>
    public const string PROVIDER_ID = "inno.animation";

    /// <summary>
    /// Gets the identity of the Animation editor panel.
    /// </summary>
    public const string PANEL_ID = "animation.editor";

    internal const string HISTORY = "inno.animation/draft";
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();

    private readonly Dictionary<string, AnimationTrackEditor> m_trackEditors = new(StringComparer.Ordinal);
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_trackEditorsChangedObservers = new();
    private readonly Dictionary<Guid, Preview> m_previews = [];
    private EventHub? m_previewEvents;
    private IEditorActions m_actions = null!;
    private IEditorDocumentService m_documents = default!;
    private AssetPipeline m_assets = default!;
    private SerializationRegistry m_serialization = default!;
    private TypeCatalog m_types = default!;

    /// <summary>
    /// Gets the workspace's animation draft store.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<AnimationAsset> drafts { get; private set; } = default!;

    /// <summary>
    /// Enumerates the track editors registered by the current generation.
    /// </summary>
    public IEnumerable<AnimationTrackEditor> trackEditors => m_trackEditors.Values;

    /// <summary>
    /// Gets the asset most recently requested by the File Browser.
    /// </summary>
    [ScriptingApiIgnore]
    public Guid requestedAssetID { get; private set; }

    /// <summary>
    /// Occurs when registered track content must be retired or refreshed.
    /// </summary>
    [ScriptingApiIgnore]
    public event Action? trackEditorsChanged
    {
        add => m_trackEditorsChangedObservers.Add(value);
        remove => m_trackEditorsChangedObservers.Remove(value);
    }

    /// <summary>
    /// Registers a track binding and its authoring controls until the owning editor module stops.
    /// </summary>
    /// <param name="editor">
    /// The track editor supplied by a running editor module.
    /// </param>
    /// <returns>
    /// The registration lease, which the module disposes during shutdown.
    /// </returns>
    public IDisposable RegisterTrackEditor(AnimationTrackEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        string bindingID = editor.bindingID;
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingID);
        m_trackEditors.Add(bindingID, editor);
        m_trackEditorsChangedObservers.snapshot?.Invoke();
        return new Registration(this, bindingID, editor);
    }

    /// <summary>
    /// Reads a detached animation draft without publishing changes to the canonical asset.
    /// </summary>
    /// <param name="assetID">
    /// The open animation's persistent identity.
    /// </param>
    /// <returns>
    /// The current draft animation.
    /// </returns>
    public AnimationAsset Read(Guid assetID) => drafts.Read(assetID);

    /// <summary>
    /// Gets the optimistic concurrency token for the currently open Animation draft.
    /// </summary>
    /// <param name="assetID">
    /// The open animation's persistent identity.
    /// </param>
    /// <returns>
    /// The revision consumed by the next editor action.
    /// </returns>
    public Guid GetRevision(Guid assetID) => drafts.GetDraft(assetID).revision;

    /// <summary>
    /// Finds a detached sample of the selected scene object playing the given animation.
    /// </summary>
    /// <param name="context">
    /// The editor workspace supplying the active scenes and selection.
    /// </param>
    /// <param name="assetID">
    /// The persistent identity of the open animation.
    /// </param>
    /// <param name="interest">
    /// The playback consumer's property projection interest.
    /// </param>
    /// <returns>
    /// The latest matching sample, or null while unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationPlaybackView? FindSelectedPlayback(
        EditorContext context,
        Guid assetID,
        ScenePropertyProjectionInterest interest
    ) {
        if (!context.modules.TryGet(out SceneQueries? queries) || queries.playPropertyVersion is null
            || context.queries.GetSelection().primaryReference is not { } selected
            || queries.FindHierarchyTarget(selected) is not { } snapshot
        ) {
            interest.SetTargets([]);
            return null;
        }
        EditorObjectReference? owner = snapshot.kind switch
        {
            SceneObjectKind.Object => selected,
            SceneObjectKind.Component => snapshot.parent,
            _ => null
        };
        interest.SetTargets(owner.HasValue ? [owner.Value] : []);
        return owner is { } reference ? GetPlayback(queries, reference, assetID) : null;
    }

    /// <summary>
    /// Reads sampled playback for an exact scene object without waiting for the worker.
    /// </summary>
    /// <param name="queries">
    /// The current scene projection.
    /// </param>
    /// <param name="reference">
    /// The exact scene object reference.
    /// </param>
    /// <param name="assetID">
    /// The required controller asset.
    /// </param>
    /// <returns>
    /// A detached playback sample, or null until a compatible sample is available.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationPlaybackView? GetPlayback(
        SceneQueries queries,
        EditorObjectReference reference,
        Guid assetID
    ) {
        if (queries.playPropertyVersion is null
            || queries.FindHierarchyTarget(reference) is not { kind: SceneObjectKind.Object, isMissing: false }
        ) {
            return null;
        }
        ScenePropertySnapshot? row = queries.GetProperties(reference)
            .FirstOrDefault(static member => member.inspection.name == nameof(AnimationPlaybackProjection));
        if (row?.json is not { } json || json == "null")
        {
            return null;
        }
        using SerializationGeneration generation = m_serialization.CaptureGeneration();
        if (m_editorValueCodec.ReadJson(json, typeof(AnimationPlaybackProjection[]), m_serialization)
            is not AnimationPlaybackProjection[] samples
        ) {
            return null;
        }
        AnimationPlaybackView? match = null;
        foreach (AnimationPlaybackProjection sample in samples)
        {
            if (sample.assetID == assetID)
            {
                if (match is not null)
                {
                    return null;
                }
                match = new AnimationPlaybackView(reference, sample);
            }
        }
        return match;
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        TypeCatalog types = context.services.Get<TypeCatalog>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_documents = interactions.documents;
        m_assets = assets;
        m_serialization = serialization;
        m_types = types;
        AssetSourceStore sources = assets.CreateSourceStore();
        drafts = new(
            assets,
            serialization,
            interactions,
            PROVIDER_ID,
            HISTORY,
            AnimationAsset.SOURCE_EXTENSION,
            "Animation",
            bytes => sources.Decode<AnimationAsset>(bytes),
            sources.Encode
        );
        drafts.Start();
        m_actions = context.actions;
        m_previewEvents = interactions.events.CreateHub();
        m_previewEvents.Listen<EditorActionClientRetiringEvent>(message =>
        {
            foreach (Preview preview in m_previews.Values.Where(item => item.owner == message.clientID).ToArray())
            {
                StopPreview(preview);
            }
        });
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        drafts.Update();
        AdvancePreviews();
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_trackEditors.Clear();
        m_trackEditorsChangedObservers.snapshot?.Invoke();
        m_previewEvents?.Dispose();
        m_previewEvents = null;
        foreach (Preview preview in m_previews.Values)
        {
            preview.playback.Dispose();
        }
        m_previews.Clear();
        drafts.Dispose();
    }

    internal void RequestOpen(Guid assetID) => requestedAssetID = assetID;

    internal bool IsOpen(Guid assetID)
        => m_documents.documents.Any(document => (
            document.assetID == assetID
            && document.providerID == PROVIDER_ID && document.isProviderAvailable
        ));

    internal EditorActionResult Apply(
        Guid assetID,
        Guid revision,
        AnimationAsset candidate,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            candidate.Validate();
            AssetDraftAssignment assignment = drafts.CaptureAssignment(assetID, candidate, revision);
            return drafts.ApplyEdit(new AssetDraftEdit { entries = [assignment] }, null, cancellationToken);
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, error.Message);
        }
    }

    internal static bool IsRecoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && RetirementPendingException.Find(error) is null;

    private sealed class Registration(
        AnimationDocuments owner,
        string bindingID,
        AnimationTrackEditor editor
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (owner.m_trackEditors.TryGetValue(bindingID, out AnimationTrackEditor? registered)
                && ReferenceEquals(registered, editor)
            ) {
                _ = owner.m_trackEditors.Remove(bindingID);
                owner.m_trackEditorsChangedObservers.snapshot?.Invoke();
            }
        }
    }
}
