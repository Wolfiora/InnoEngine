using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Api;

namespace Inno.Editor.Animation;

/// <summary>
/// Owns editable animation drafts in the workspace's document and history services.
/// </summary>
[EditorModule("animation.documents", order: 170)]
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
    private const int QUERY_BYTES_LIMIT = 64 * 1024;
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly InspectionMetadata m_inspectionMetadata = new();

    private readonly Dictionary<string, AnimationTrackEditor> m_trackEditors = new(StringComparer.Ordinal);
    private readonly IEditorDocumentService m_documents;
    private readonly AssetPipeline m_assets;
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;
    private readonly IEditorInteractionHost m_interactions;

    internal AnimationDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        TypeCatalog types,
        IEditorInteractionHost interactions
    ) {
        m_documents = interactions.documents;
        m_assets = assets;
        m_serialization = serialization;
        m_types = types;
        m_interactions = interactions;
        AssetSourceStore sources = assets.CreateSourceStore();
        this.drafts = new(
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
    }

    /// <summary>
    /// Gets the workspace's animation draft store.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<AnimationAsset> drafts { get; }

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
    public event Action? trackEditorsChanged;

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
        trackEditorsChanged?.Invoke();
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
    /// Resolves a selected controller playing the open animation in the current simulation.
    /// </summary>
    /// <param name="context">
    /// The editor workspace supplying the active scenes and selection.
    /// </param>
    /// <param name="assetID">
    /// The persistent identity of the open animation.
    /// </param>
    /// <returns>
    /// A detached observation of the unique selected playback, or null if none is selected.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationLivePlayback? FindSelectedPlayer(
        EditorContext context,
        Guid assetID
    ) {
        List<object> targets = [];
        context.queries.GetSelection().CopyTargets(context, targets);
        GameObject? owner = targets.LastOrDefault() switch
        {
            GameComponent { isDestroyed: false } component => component.gameObject,
            GameObject entity => entity,
            _ => null
        };
        return owner is null ? null : FindPlayer(owner, assetID);
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => drafts.Start();

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => drafts.Update();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_trackEditors.Clear();
        trackEditorsChanged?.Invoke();
        drafts.Dispose();
    }

    internal AnimationLivePlayback? FindPlayer(
        GameObject target,
        Guid assetID,
        Guid playbackID = default
    ) => Inspect(target, new AnimationControllerQuery { assetID = assetID, playbackID = playbackID }, edit: false);

    internal AnimationLivePlayback? SetPlaybackParameter(
        GameObject target,
        Guid assetID,
        Guid playbackID,
        AnimationParameter value
    ) => Inspect(
        target,
        new AnimationControllerQuery { assetID = assetID, playbackID = playbackID, hasChange = true, change = value },
        edit: true
    );

    internal AnimationLivePlayback? StartPlayback(
        GameObject target,
        Guid assetID
    ) => Inspect(target, new AnimationControllerQuery { assetID = assetID, start = true }, edit: true);

    internal GameObject? FindPlayObject(
        Guid sceneID,
        Guid objectID
    ) => m_interactions.TryGetModule(out IEditorSceneWorkspace? workspace) && workspace is { canPersist: false }
         ? workspace.scenes
             .FirstOrDefault(scene => scene.identity.persistentID == sceneID)
             ?.GetObjects()
             .FirstOrDefault(owner => !owner.isDestroyed && owner.identity.persistentID == objectID)
         : null;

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

    private AnimationLivePlayback? Inspect(
        GameObject target,
        AnimationControllerQuery query,
        bool edit
    ) {
        if (target.isDestroyed || !m_interactions.TryGetModule(out IEditorSceneWorkspace? workspace)
            || workspace is not { canPersist: false } || !workspace.scenes.Contains(target.scene)
            || !m_interactions.TryGetModule(out IEditorPlayModeRuntime? playMode) || playMode is null
        ) {
            return null;
        }
        query.targetID = target.identity.persistentID;
        AnimationControllerInspection? inspection;
        if (playMode.session is { } session)
        {
            if (target.identity.runtimeIdentity?.domainID != session.identities.domainID
                || !session.subsystems.TryGetSubsystem(out AnimationRuntime? runtime) || runtime is null
            ) {
                return null;
            }
            inspection = runtime.InspectController(
                query,
                id => (
                    session.scenes.Find<EngineObject>(id) is { isDestroyed: false } destination
                    ? new AnimationTarget(destination.identity)
                    : default
                ),
                LoadController
            );
        }
        else if (playMode.InspectAnimation(m_serialization.CaptureSnapshot(query).ToArray(QUERY_BYTES_LIMIT), edit) is { } reply)
        {
            inspection = m_serialization.Deserialize<AnimationControllerInspection>(reply.Span);
        }
        else
        {
            return null;
        }
        if (inspection is null || inspection.targetID != query.targetID || inspection.assetID != query.assetID
            || query.playbackID != Guid.Empty && inspection.playbackID != query.playbackID
        ) {
            return null;
        }
        return new AnimationLivePlayback(inspection, EditorObjectReference.Capture(target), LoadController(query.assetID));

        AnimationAsset? LoadController(Guid id) => m_assets.TryLoad(id, out AnimationAsset? asset) ? asset : null;
    }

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
                owner.trackEditorsChanged?.Invoke();
            }
        }
    }
}
