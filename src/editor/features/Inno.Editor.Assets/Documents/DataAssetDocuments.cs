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

namespace Inno.Editor.Assets;

/// <summary>
/// Owns the default editor for native data assets and publishes detached Inspector values.
/// </summary>
[EditorModule("assets.data-documents", order: 160)]
public sealed class DataAssetDocuments : EditorModule
{
    internal const string C_HISTORY = "inno.data-asset/draft";
    private readonly AssetPipeline m_assets;
    private readonly SerializationRegistry m_serialization;
    private readonly AssetDraftDocuments<AssetObject> m_drafts;

    internal DataAssetDocuments(
        AssetPipeline assets,
        SerializationRegistry serialization,
        EditorInteractions interactions
    ) {
        m_assets = assets;
        m_serialization = serialization;
        m_drafts = new(assets, serialization, interactions, "inno.data-asset", C_HISTORY, ".iasset", "Data Asset");
    }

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
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.GetDraft(assetID);
        try
        {
            AssetObject asset = m_drafts.Read(assetID);
            var references = new DataAssetReferences(m_assets, draft.path);
            DataAssetProperty[] properties = m_serialization.GetProperties(asset)
                .Where(static property => IsVisible(property))
                .Select(property => Capture(property, references))
                .ToArray();
            return new(draft.documentID, draft.revision, draft.path, draft.readOnly, draft.error, Array.AsReadOnly(properties));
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
    public IReadOnlyList<(AssetPath path, string token)> GetReferenceChoices(
        AssetPath owner,
        string contract
    ) {
        ScopedAssetLookup scoped = m_assets.ForScope(AssetScopeRules.ReadPathScope(owner));
        List<(AssetPath path, string token)> choices = [];
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (!m_assets.TryGetInfo(path, out AssetInfo? info) || info is null || info.stableAssetTypeID == Guid.Empty
                || !m_assets.TryGetAssetType(path, out Type? assetType) || !MatchesType(assetType, contract)
                || !scoped.CanAccess(path)
            ) {
                continue;
            }
            choices.Add((path, DataAssetReferences.Format(info)));
        }
        return choices;
    }

    internal AssetDraftDocuments<AssetObject> drafts => m_drafts;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => m_drafts.Start();

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => m_drafts.Update();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => m_drafts.Dispose();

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
        SerializedProperty? property = m_serialization.GetProperties(candidate).SingleOrDefault(value => value.name == edit.property);
        if (property is null || !IsVisible(property) || !IsWritable(property))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The property is not editable.");
        }
        object? value = EditorValueCodec.ReadJson(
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

    private DataAssetProperty Capture(
        SerializedProperty property,
        DataAssetReferences references
    ) {
        IReadOnlyList<EditorActionValueContract> contracts = EditorValueCodec.Describe(property.propertyType, m_serialization);
        try
        {
            string json = EditorValueCodec.WriteJson(property.GetValue(), property.propertyType, m_serialization, references);
            return new(property.name, IsWritable(property), contracts, json, string.Empty);
        }
        catch (Exception error) when (Recoverable(error) || error is NotSupportedException)
        {
            return new(property.name, false, contracts, null, error.Message);
        }
    }

    private static bool IsVisible(SerializedProperty property)
        => property.canRead && (property.visibility & PropertyVisibility.RuntimeGet) != 0;

    private static bool IsWritable(SerializedProperty property)
    {
        const PropertyVisibility C_PERSISTENCE = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        return property.canWrite && (property.visibility & C_PERSISTENCE) == C_PERSISTENCE;
    }

    private static bool MatchesType(
        Type? type,
        string contract
    ) {
        for (Type? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (EditorValueCodec.Describe(candidate, null)[0].contract == contract)
            {
                return true;
            }
        }
        return false;
    }
}
