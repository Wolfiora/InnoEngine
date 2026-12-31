using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Owns the default editor for native data assets and publishes detached Inspector values.
/// </summary>
[EditorModule("assets.data-documents", order = 160)]
public sealed partial class DataAssetDocuments : EditorModule, IEditorDataInspector
{
    internal const string HISTORY = "inno.data-asset/draft";

    private readonly AssetReferenceChoices m_assetReferenceChoices = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly AssetScopeRules m_assetScopeRules = new();
    private IEditorInteractionHost m_interactions = default!;
    private AssetPipeline m_assets = default!;
    private SerializationRegistry m_serialization = default!;
    private AssetSourceStore m_sources = default!;
    private AssetDraftDocuments<AssetObject> m_drafts = default!;

    /// <summary>
    /// Opens the native data source in the shared document service.
    /// </summary>
    /// <param name="path">
    /// The mounted native data asset path.
    /// </param>
    /// <returns>
    /// The persistent source identity.
    /// </returns>
    public Guid Open(AssetPath path) => m_drafts.Open(path);

    /// <summary>
    /// Reads one open draft as an immutable property snapshot.
    /// </summary>
    /// <param name="assetID">
    /// The persistent source identity.
    /// </param>
    /// <returns>
    /// The current draft revision and its property values.
    /// </returns>
    public DataAssetInspection Inspect(Guid assetID)
    {
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.RequireOpen(assetID);
        try
        {
            AssetObject asset = m_drafts.Read(assetID);
            var references = new DataAssetReferences(m_assets, draft.path);
            IReadOnlyList<NativeDataField>? fields = m_sources.ReadDataFields(asset);
            DataAssetProperty[] properties;
            if (fields is null)
            {
                properties = m_serialization.GetProperties(asset)
                    .Where(static property => IsVisible(property))
                    .Select(property => Capture(
                        property.name,
                        property.propertyType,
                        property.GetValue(),
                        IsWritable(property),
                        references
                    ))
                    .ToArray();
            }
            else
            {
                properties = fields.Where(field => field.visibility.HasFlag(PropertyVisibility.RuntimeGet))
                    .Select(field => (
                        field.type is { } type
                        ? Capture(field.name, type, field.value, field.writable, references)
                        : new DataAssetProperty(field.name, false, [], null, "This value requires the script's asset editor.")
                    ))
                    .ToArray();
            }
            return new(draft.documentID, draft.revision, draft.path, draft.readOnly, draft.error, Array.AsReadOnly(properties))
            {
                assetType = asset.GetType()
            };
        }
        catch (Exception error) when (Recoverable(error))
        {
            return new(draft.documentID, draft.revision, draft.path, draft.readOnly, error.Message, []);
        }
    }

    /// <summary>
    /// Lists catalog references compatible with one asset property declaration and owner scope.
    /// </summary>
    /// <param name="owner">
    /// The source holding the reference.
    /// </param>
    /// <param name="contract">
    /// The declared reference contract from the property snapshot.
    /// </param>
    /// <returns>
    /// Mounted paths and neutral asset reference tokens.
    /// </returns>
    public IReadOnlyList<AssetReferenceChoice> GetReferenceChoices(
        AssetPath owner,
        string contract
    ) => m_assetReferenceChoices.Read(m_assets, m_assetScopeRules.ReadReferenceScope(owner), type => MatchesType(type, contract), contract);

    Guid IEditorDataInspector.GetDataType(Guid assetID)
        => m_assets.TryGetInfo(assetID, out AssetInfo? info) ? info!.stableAssetTypeID : Guid.Empty;

    bool IEditorDataInspector.Build(
        EditorPanelContent content,
        EditorInspectorTarget target,
        IReadOnlyList<AuthoringInspector> properties
    ) {
        DataAssetInspection draft = Inspect(target.assetID);
        if (target.revision != Guid.Empty && draft.revision != target.revision)
        {
            return false;
        }
        foreach (AuthoringInspector declaration in properties)
        {
            DataAssetProperty? property = draft.properties.SingleOrDefault(item => item.name == declaration.property);
            if (property is null)
            {
                return false;
            }
            content.AddLabel(property.json ?? "Unavailable");
            if (!draft.readOnly && !target.isReadOnly)
            {
                var edit = new DataAssetPropertyEdit
                {
                    assetID = target.assetID,
                    revision = draft.revision,
                    property = declaration.property,
                    json = declaration.assignmentJson!
                };
                EditorActionRequest request = m_interactions.CreateRequest(AssetActionIDs.EDIT_DATA_PROPERTY, edit);
                content.AddButton(declaration.label, () => m_interactions.Execute(request));
            }
        }
        return true;
    }

    internal AssetDraftDocuments<AssetObject> drafts => m_drafts;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_assets = assets;
        m_interactions = interactions;
        m_serialization = serialization;
        m_sources = assets.CreateSourceStore();
        m_drafts = new(
            assets,
            serialization,
            interactions,
            "inno.data-asset",
            HISTORY,
            [".iasset"],
            "Data Asset",
            bytes => m_sources.Decode<AssetObject>(bytes),
            m_sources.Encode,
            OwnsEditorSource
        );
        m_drafts.Start();
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        m_drafts.Update();
        CompleteCommand();
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        CancelCommand();
        m_drafts.Dispose();
    }

    internal EditorActionResult Apply(
        DataAssetPropertyEdit edit,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.GetDraft(edit.assetID);
        if (edit.revision != draft.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The source draft changed after the field was read.");
        }
        AssetObject candidate = m_drafts.Read(edit.assetID);
        if (m_sources.ReadDataFields(candidate) is { } fields)
        {
            NativeDataField? field = fields.SingleOrDefault(item => item.name == edit.property);
            if (field?.type is null || !field.writable || !field.visibility.HasFlag(PropertyVisibility.RuntimeGet))
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The property is not editable.");
            }
            var references = new DataAssetReferences(m_assets, draft.path);
            object? incoming = m_editorValueCodec.ReadJson(edit.json, field.type, m_serialization, references);
            m_sources.SetDataField(candidate, field.name, incoming);
            AssetDraftAssignment change = m_drafts.CaptureAssignment(edit.assetID, candidate, edit.revision);
            return m_drafts.ApplyEdit(new AssetDraftEdit { entries = [change] }, null, cancellationToken);
        }
        SerializedProperty? property = m_serialization.GetProperties(candidate).SingleOrDefault(value => value.name == edit.property);
        if (property is null || !IsVisible(property) || !IsWritable(property))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The property is not editable.");
        }
        object? value = m_editorValueCodec.ReadJson(
            edit.json,
            property.propertyType,
            m_serialization,
            new DataAssetReferences(m_assets, draft.path)
        );
        property.SetValue(value);
        AssetDraftAssignment assignment = m_drafts.CaptureAssignment(edit.assetID, candidate, edit.revision);
        return m_drafts.ApplyEdit(new AssetDraftEdit { entries = [assignment] }, null, cancellationToken);
    }

    internal static bool Recoverable(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
           && RetirementPendingException.Find(error) is null;

    internal static bool MatchesType(
        Type? type,
        string contract
    ) {
        var codec = new EditorValueCodec();
        for (Type? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (codec.Describe(candidate, null)[0].contract == contract)
            {
                return true;
            }
        }
        return false;
    }

    private DataAssetProperty Capture(
        string name,
        Type type,
        object? value,
        bool writable,
        DataAssetReferences references
    ) {
        IReadOnlyList<EditorActionValueContract> contracts = m_editorValueCodec.Describe(type, m_serialization);
        try
        {
            EditorValueInspection captured = m_editorValueCodec.InspectValue(value, type, m_serialization, references);
            return new DataAssetProperty(
                name,
                writable && captured.isComplete,
                captured.convertedContracts ?? contracts,
                captured.json,
                string.Empty
            )
            {
                captured = captured
            };
        }
        catch (Exception error) when (Recoverable(error) || error is NotSupportedException)
        {
            return new(name, false, contracts, null, error.Message);
        }
    }

    private static bool IsWritable(SerializedProperty property)
    {
        const PropertyVisibility PERSISTENCE = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        return property.canWrite && (property.visibility & PERSISTENCE) == PERSISTENCE;
    }

    private static bool IsVisible(SerializedProperty property)
        => property.canRead && (property.visibility & PropertyVisibility.RuntimeGet) != 0;
}
