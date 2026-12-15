using System;
using System.IO;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Scripting.Api;

namespace Inno.Editor.Rendering;

/// <summary>
/// Edits Pipeline sources and typed extension settings without changing canonical rendering assets before Save.
/// </summary>
[EditorModule("rendering.pipeline-documents", order = 170)]
public sealed partial class PipelineDocuments : EditorModule
{
    internal const string HISTORY = "inno.pipeline/draft";
    private TypeCatalog m_types = default!;

    /// <summary>
    /// Gets the authoritative asset pipeline used by source inspectors.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetPipeline assets { get; private set; } = default!;

    /// <summary>
    /// Gets the current owner serialization registry.
    /// </summary>
    [ScriptingApiIgnore]
    public SerializationRegistry serialization { get; private set; } = default!;

    /// <summary>
    /// Gets the source draft owner shared by Pipeline inspectors.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetDraftDocuments<RenderPipelineAsset> drafts { get; private set; } = default!;

    /// <summary>
    /// Opens a native Pipeline source in the shared document service, including failed imports.
    /// </summary>
    /// <param name="path">
    /// Mounted source path.
    /// </param>
    /// <returns>
    /// The persistent source identity used by draft operations.
    /// </returns>
    public Guid Open(AssetPath path) => drafts.Open(path);

    /// <summary>
    /// Reads a detached current-generation Pipeline value; its referenced canonical assets must not be mutated.
    /// </summary>
    /// <param name="assetID">
    /// Open Pipeline identity.
    /// </param>
    /// <returns>
    /// The unsaved native Pipeline value.
    /// </returns>
    public RenderPipelineAsset Read(Guid assetID) => drafts.Read(assetID);

    /// <summary>
    /// Restores detached settings using the current type and serialization generation.
    /// </summary>
    /// <param name="state">
    /// Neutral settings retaining their stable type identity and properties.
    /// </param>
    /// <returns>
    /// The detached settings, or null when the extension is temporarily unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public ISerializable? RestoreSettings(SerializedRenderExtensionState state)
    {
        if (state.stableTypeId == Guid.Empty)
        {
            return null;
        }
        Type type = m_types.Resolve(new TypeRef(state.stableTypeId));
        if (Activator.CreateInstance(type) is not ISerializable settings)
        {
            throw new InvalidOperationException("Pipeline settings must be a constructible native serializable type.");
        }
        assets.RestoreProperties(state.stableTypeId, state.propertyData, settings);
        return settings;
    }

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
        TypeCatalog types = context.services.Get<TypeCatalog>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        this.assets = assets;
        this.serialization = serialization;
        m_types = types;
        AssetSourceStore sources = assets.CreateSourceStore();
        this.drafts = new(
            assets,
            serialization,
            interactions,
            "inno.pipeline",
            HISTORY,
            ".irenderpipeline",
            "Pipeline",
            bytes => sources.Decode<RenderPipelineAsset>(bytes),
            sources.Encode
        );
        drafts.Start();
    }

    /// <summary>
    /// Advances this feature using the current runtime state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnUpdate(EditorContext context) => drafts.Update();

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context) => drafts.Dispose();

    internal static bool Recoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && RetirementPendingException.Find(error) is null;
}
