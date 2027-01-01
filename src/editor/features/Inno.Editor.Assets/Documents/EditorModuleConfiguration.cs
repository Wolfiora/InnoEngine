using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Reads and edits the serialized configuration of active Editor modules.
/// </summary>
[EditorModule("assets.module-configuration")]
public sealed class EditorModuleConfiguration : EditorModule
{
    internal const string HISTORY = "inno.editor-module/configuration";
    private readonly AssetReferenceChoices m_assetReferenceChoices = new();
    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    private AssetPipeline m_pipeline = default!;
    private SerializationRegistry m_serialization = default!;
    private IEditorInteractionHost m_interactions = default!;
    private DataAssetReferences m_references = default!;
    private ScopedAssetLookup m_visibleAssets = default!;
    private SerializationContext m_context = default!;
    private long m_assetRevision = -1;

    /// <summary>
    /// Reads visible configuration fields and their edit revisions.
    /// </summary>
    /// <param name="id">
    /// The active module's declared identifier.
    /// </param>
    /// <returns>
    /// The visible fields and the revisions required to submit their edits.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<(DataAssetProperty field, string? revision)> Inspect(string id)
        => m_interactions.FindModule(id) is { } module
           ? m_serialization.GetProperties(module).Where(IsVisible).Select(property => ReadField(module, property)).ToArray()
           : [];

    /// <summary>
    /// Lists project assets assignable to a configuration field.
    /// </summary>
    /// <param name="contract">
    /// The field's reference contract.
    /// </param>
    /// <returns>
    /// The matching mounted paths and their serialized reference tokens.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<AssetReferenceChoice> GetReferenceChoices(string contract)
        => m_assetReferenceChoices.Read(
            m_pipeline,
            AssetDeploymentScope.AuthoringOnly,
            type => DataAssetDocuments.MatchesType(type, contract),
            contract
        );

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        long revision = m_pipeline.revision;
        if (m_assetRevision == revision)
        {
            return;
        }
        m_assetRevision = revision;
        foreach ((string id, _, _, _) in m_interactions.GetModuleDeclarations())
        {
            if (m_interactions.FindModule(id) is not { } module)
            {
                continue;
            }
            bool changed = false;
            foreach (SerializationMemberMetadata member in m_serialization.GetMetadata(module.GetType()).members)
            {
                if (typeof(AssetObject).IsAssignableFrom(member.type)
                    && (member.visibility & (PropertyVisibility.Serialize | PropertyVisibility.Deserialize))
                       == (PropertyVisibility.Serialize | PropertyVisibility.Deserialize)
                    && member.GetValue(module) is AssetObject asset
                    && NeedsReferenceRefresh(asset)
                ) {
                    byte[] value = Capture(module, member.name);
                    changed |= m_serialization.RestorePropertiesData(module, value, context: m_context).restoredCount == 1;
                }
            }
            if (changed)
            {
                m_interactions.NotifyModuleConfigurationChanged(module);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline pipeline = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_pipeline = pipeline;
        m_serialization = serialization;
        m_interactions = interactions;
        m_references = new(pipeline, AssetDeploymentScope.AuthoringOnly, requireAvailable: true);
        m_visibleAssets = pipeline.ForScope(AssetDeploymentScope.AuthoringOnly);
        m_context = m_assetSerializationContext.Create(m_visibleAssets);
    }

    internal EditorActionResult Edit(EditorModulePropertyEdit edit)
    {
        (EditorModule module, SerializedProperty property) = Resolve(edit.module, edit.property);
        byte[] before = Capture(module, property.name);
        if (CreateRevision(before) != edit.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The module property changed after the field was read.");
        }

        object? value = m_editorValueCodec.ReadJson(edit.json, property.propertyType, m_serialization, m_references);
        object? original = property.GetValue();
        if (Equals(original, value))
        {
            return EditorActionResult.Success();
        }

        var data = new ChangeData(edit.module, edit.property, before, []);
        ApplyWithCompensation(module, data, () =>
        {
            property.SetValue(value);
            byte[] after = Capture(module, property.name);
            m_interactions.NotifyModuleConfigurationChanged(module);
            var change = new EditorHistoryChange(
                HISTORY,
                EditorHistoryPayload.FromBytes(JsonSerializer.SerializeToUtf8Bytes(data with { after = after }))
            );
            try
            {
                m_interactions.history.RecordApplied("Edit " + property.name, change);
            }
            catch
            {
                change.Dispose();
                throw;
            }
        });
        return EditorActionResult.Success();
    }

    internal void VerifyHistory(
        ChangeData data,
        EditorHistoryDirection direction
    ) {
        (EditorModule module, _) = Resolve(data.module, data.property);
        byte[] expected = direction == EditorHistoryDirection.Undo ? data.after : data.before;
        if (!Capture(module, data.property).AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException("The module property no longer matches the history entry.");
        }
    }

    internal void ApplyHistory(
        ChangeData data,
        EditorHistoryDirection direction
    ) {
        (EditorModule module, _) = Resolve(data.module, data.property);
        bool undo = direction == EditorHistoryDirection.Undo;
        byte[] expected = undo ? data.after : data.before;
        byte[] next = undo ? data.before : data.after;
        ApplyWithCompensation(module, data with { before = expected }, () => RestoreAndNotify(module, next));
    }

    private bool NeedsReferenceRefresh(AssetObject asset)
    {
        if (asset.identity.persistentID == Guid.Empty)
        {
            return false;
        }
        if (!m_pipeline.TryGetInfo(asset.identity.persistentID, out AssetInfo? info)
            || info is not { status: AssetImportStatus.Imported }
            || !m_visibleAssets.CanAccess(info.assetPath)
        ) {
            return !asset.isMissing;
        }
        return asset.isMissing || asset.assetPath != info.assetPath;
    }

    private (DataAssetProperty field, string? revision) ReadField(
        EditorModule module,
        SerializedProperty property
    ) {
        IReadOnlyList<EditorActionValueContract> contracts = m_editorValueCodec.Describe(property.propertyType, m_serialization);
        try
        {
            object? value = property.GetValue();
            IReadOnlyList<EditorActionValueContract>? converted = null;
            string json = value is AssetObject { isMissing: true } missing
                          ? JsonSerializer.Serialize($"missing/{missing.identity.persistentID:D}")
                          : m_editorValueCodec.CaptureJson(value, property.propertyType, m_serialization, m_references, out converted);
            string? revision = IsWritable(property) ? CreateRevision(Capture(module, property.name)) : null;
            return (new(property.name, revision is not null, converted ?? contracts, json, string.Empty), revision);
        }
        catch (Exception error) when (DataAssetDocuments.Recoverable(error) || error is NotSupportedException)
        {
            return (new(property.name, false, contracts, null, error.Message), null);
        }
    }

    private (EditorModule module, SerializedProperty property) Resolve(
        string id,
        string name
    ) {
        EditorModule module = m_interactions.FindModule(id)
                              ?? throw new InvalidOperationException("The selected module is unavailable.");
        SerializedProperty? property = m_serialization.GetProperties(module).SingleOrDefault(value => value.name == name);
        if (property is null || !IsVisible(property) || !IsWritable(property))
        {
            throw new InvalidOperationException("The module property is not editable.");
        }
        return (module, property);
    }

    private byte[] Capture(
        EditorModule module,
        string name
    ) => m_serialization.CapturePropertyData(module, name, m_context);

    private string CreateRevision(byte[] data)
    {
        Guid generation = m_interactions.Describe(EditorModulePropertyEdit.ACTION).FirstOrDefault()?.generation ?? Guid.Empty;
        return $"{generation:D}/{Convert.ToBase64String(data)}";
    }

    private void RestoreAndNotify(
        EditorModule module,
        byte[] value
    ) {
        if (m_serialization.RestorePropertiesData(module, value, context: m_context).restoredCount != 1)
        {
            throw new InvalidOperationException("The module property could not be restored.");
        }
        m_interactions.NotifyModuleConfigurationChanged(module);
    }

    private void ApplyWithCompensation(
        EditorModule module,
        ChangeData data,
        Action apply
    ) {
        try
        {
            apply();
        }
        catch (Exception failure)
        {
            try
            {
                RestoreAndNotify(module, data.before);
            }
            catch (Exception compensation)
            {
                throw new AggregateException("Failed to restore the previous module configuration.", failure, compensation);
            }
            throw;
        }
    }

    private static bool IsWritable(SerializedProperty property)
        => property.canWrite && (property.visibility & PropertyVisibility.Show) == PropertyVisibility.Show;

    private static bool IsVisible(SerializedProperty property)
        => property.canRead && (property.visibility & PropertyVisibility.RuntimeGet) != 0;

    internal sealed record ChangeData(
        string module,
        string property,
        byte[] before,
        byte[] after
    ) {
        internal static ChangeData Read(EditorHistoryChange change)
        {
            ChangeData? data = JsonSerializer.Deserialize<ChangeData>(change.payload.ReadBytes());
            return data is { module.Length: > 0, property.Length: > 0, before.Length: > 0, after.Length: > 0 }
                   ? data
                   : throw new InvalidDataException("Invalid module configuration history payload.");
        }
    }
}
