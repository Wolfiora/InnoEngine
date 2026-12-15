using System;
using System.IO;
using System.Runtime.CompilerServices;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Scripting.Api;

using MaterialDraft = Inno.Editor.Assets.AssetDraftDocuments<Inno.Rendering.Assets.MaterialAsset>.Draft;

namespace Inno.Editor.Shaders;

/// <summary>
/// Owns Material authoring sessions; native source editing uses the shared asset draft lifecycle.
/// </summary>
[EditorModule("rendering.material-documents", order = 170)]
public sealed partial class MaterialDocuments : EditorModule
{
    internal const string HISTORY = "inno.material/draft";
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly ConditionalWeakTable<ShaderAsset, PresentationCache> m_presentations = new();
    private AssetDraftDocuments<MaterialAsset> m_documents = default!;
    private SerializationRegistry m_serialization = default!;

    /// <summary>
    /// Gets the authoritative asset catalog used by source-aware inspectors.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetPipeline assets { get; private set; } = default!;

    /// <summary>
    /// Opens native source, including a source with failed import, without publishing its draft.
    /// </summary>
    /// <param name="path">
    /// Mounted Material source path.
    /// </param>
    /// <returns>
    /// The persistent identity used for subsequent draft operations.
    /// </returns>
    public Guid Open(AssetPath path) => m_documents.Open(path);

    /// <summary>
    /// Resolves the source draft for a canonical Material identity.
    /// </summary>
    /// <param name="material">
    /// The current canonical Material whose source is edited.
    /// </param>
    /// <returns>
    /// The generation-scoped editable source draft.
    /// </returns>
    [ScriptingApiIgnore]
    public MaterialDraft Open(MaterialAsset material)
    {
        if (!assets.TryGetInfo(material.identity.persistentID, out AssetInfo? info) || info is null)
        {
            throw new IOException("The Material source identity is unavailable.");
        }
        return OpenDraft(info.assetPath);
    }

    /// <summary>
    /// Reads a detached current-generation Material; referenced assets remain canonical read-only inputs.
    /// </summary>
    /// <param name="assetID">
    /// Open Material source identity.
    /// </param>
    /// <returns>
    /// The current unsaved Material value.
    /// </returns>
    public MaterialAsset Read(Guid assetID) => m_documents.Read(assetID);

    /// <summary>
    /// Opens the current source draft without publishing it.
    /// </summary>
    /// <param name="path">
    /// The isolated Material source path.
    /// </param>
    /// <returns>
    /// The generation-scoped draft; callers must not retain it across a reload.
    /// </returns>
    [ScriptingApiIgnore]
    public MaterialDraft OpenDraft(AssetPath path) => m_documents.GetDraft(Open(path));

    /// <summary>
    /// Reads parameter presentation from the current authoring Shader graph.
    /// </summary>
    /// <param name="shader">
    /// The canonical Shader used by the Material.
    /// </param>
    /// <param name="propertyID">
    /// The stable binding identity.
    /// </param>
    /// <param name="error">
    /// Receives the source diagnostic, or an empty string when presentation is available.
    /// </param>
    /// <returns>
    /// Detached presentation values; an unavailable graph uses the ordinary presentation defaults.
    /// </returns>
    [ScriptingApiIgnore]
    public ShaderParameterPresentation Presentation(
        ShaderAsset shader,
        ShaderPropertyID propertyID,
        out string error
    ) {
        PresentationCache cache = m_presentations.GetValue(shader, static _ => new PresentationCache());
        if (cache.contentVersion != shader.contentVersion)
        {
            cache.contentVersion = shader.contentVersion;
            cache.graph = null;
            cache.error = string.Empty;
            try
            {
                cache.graph = m_shaderGraphArtifact.ReadDocument(m_shaderGraphArtifact.Read(shader, assets), m_serialization);
            }
            catch (Exception failure) when (Recoverable(failure))
            {
                cache.error = failure.Message;
            }
        }

        error = cache.error;
        return cache.graph is null
               ? new ShaderParameterPresentation()
               : ShaderParameterPresentation.Read(cache.graph, propertyID, m_serialization, m_assetSerializationContext.Create(assets));
    }

    internal IEditorInteractionHost interactions { get; private set; } = null!;

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        this.assets = assets;
        this.interactions = interactions;
        m_serialization = serialization;
        AssetSourceStore sources = assets.CreateSourceStore();
        m_documents = new(
            assets,
            serialization,
            interactions,
            "inno.material",
            HISTORY,
            ".imaterial",
            "Material",
            bytes => sources.Decode<MaterialAsset>(bytes),
            sources.Encode
        );
        m_documents.Start();
    }

    /// <summary>
    /// Advances this feature using the current runtime state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnUpdate(EditorContext context) => m_documents.Update();

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        m_presentations.Clear();
        m_documents.Dispose();
    }

    internal void ValidateHistoryPayload(EditorHistoryChange change) => m_documents.ValidateHistoryPayload(change);

    internal void ValidateHistory(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => m_documents.ValidateHistory(change, direction);

    internal void ApplyHistory(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => m_documents.ApplyHistory(change, direction);

    internal bool TryMergeHistory(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) => m_documents.TryMergeHistory(older, newer, out merged);

    internal static bool Recoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && RetirementPendingException.Find(error) is null;

    private sealed class PresentationCache
    {
        internal long contentVersion = -1;
        internal GraphDocument? graph;
        internal string error = string.Empty;
    }
}
