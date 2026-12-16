using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Captures read-only asset information when no specialized inspector owns the selection.
/// </summary>
[EditorModule("assets.fallback-inspection")]
public sealed class AssetFallbackInspection : EditorModule
{
    private readonly EditorValueCodec m_editorValueCodec = new();
    private AssetPipeline m_pipeline = default!;
    private SerializationRegistry m_serialization = default!;

    /// <summary>
    /// Reads detached display rows from the asset catalog, mounted source and visible serialization metadata.
    /// </summary>
    /// <param name="path">
    /// The selected mounted source path, if any.
    /// </param>
    /// <param name="selected">
    /// The selected object, when the selection carries an object rather than a source entry.
    /// </param>
    /// <returns>
    /// The type label, read-only rows and import diagnostics without retaining the selected asset or importer.
    /// </returns>
    [ScriptingApiIgnore]
    public (string kind, IReadOnlyList<(string label, string value)> rows, IReadOnlyList<string> diagnostics) Inspect(
        AssetPath path,
        object? selected
    ) {
        AssetInfo? info = null;
        Type? assetType = selected?.GetType();
        if (path.isValid)
        {
            _ = m_pipeline.TryGetInfo(path, out info);
            if (assetType is null)
            {
                _ = m_pipeline.TryGetAssetType(path, out assetType);
            }
        }
        string kind = assetType?.Name ?? "File";
        string name = path.isValid && path.localPath.Length != 0 ? Path.GetFileName(path.localPath) : kind;
        List<(string label, string value)> rows = [("Name", name), ("Type", kind)];
        if (path.isValid)
        {
            rows.Add(("Path", path.ToString()));
        }
        Guid? identity = info?.persistentID ?? (selected as AssetObject)?.identity.persistentID;
        if (identity is { } id && id != Guid.Empty)
        {
            rows.Add(("GUID", id.ToString("D")));
        }
        if (path.isValid)
        {
            AddSourceDetails(path, rows);
            rows.Add(("Importer", string.IsNullOrEmpty(info?.importerID) ? "None" : info.importerID));
            rows.Add(("Import state", info?.status.ToString() ?? "Not cataloged"));
            rows.Add(("Diagnostics", (info?.diagnostics.Count ?? 0).ToString(CultureInfo.InvariantCulture)));
        }
        AddProperties(selected as ISerializable, rows, string.Empty, path);
        if (info is not null && info.importerID.Length > 0)
        {
            try
            {
                AddProperties(m_pipeline.GetImportSettings(path).value, rows, "Import · ", path);
            }
            catch (Exception error) when (
                DataAssetDocuments.Recoverable(error)
                || (error is InvalidDataException or NotSupportedException && RetirementPendingException.Find(error) is null)
            )
            {
                rows.Add(("Import settings", error.Message));
            }
        }
        return (kind, rows.AsReadOnly(), info?.diagnostics.ToArray() ?? []);
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline pipeline = context.services.Get<AssetPipeline>();
        SerializationRegistry serialization = context.services.Get<SerializationRegistry>();
        m_pipeline = pipeline;
        m_serialization = serialization;
    }

    private void AddSourceDetails(
        AssetPath path,
        List<(string label, string value)> rows
    ) {
        AssetSourceMount? mount = m_pipeline.sourceMounts.FirstOrDefault(source => source.id == path.source);
        if (mount is null)
        {
            return;
        }
        try
        {
            var file = new FileInfo(mount.Resolve(path.localPath));
            if (file.Exists)
            {
                rows.Add(("Size", file.Length.ToString(CultureInfo.InvariantCulture) + " bytes"));
                rows.Add(("Modified", file.LastWriteTimeUtc.ToString("u", CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception error) when (DataAssetDocuments.Recoverable(error))
        {
            rows.Add(("Source", error.Message));
        }
    }

    private void AddProperties(
        ISerializable? selected,
        List<(string label, string value)> rows,
        string prefix,
        AssetPath path
    ) {
        if (selected is null)
        {
            return;
        }
        DataAssetReferences? references = path.isValid ? new DataAssetReferences(m_pipeline, path) : null;
        foreach (SerializedProperty property in m_serialization.GetProperties(selected))
        {
            if ((property.visibility & PropertyVisibility.Serialize) == 0)
            {
                continue;
            }
            try
            {
                string value = m_editorValueCodec.WriteJson(property.GetValue(), property.propertyType, m_serialization, references);
                rows.Add((prefix + property.name, value));
            }
            catch (Exception error) when (IsUnavailableProperty(error))
            {
                rows.Add((prefix + property.name, "Unavailable"));
            }
        }
    }

    private static bool IsUnavailableProperty(Exception error)
        => DataAssetDocuments.Recoverable(error) || error is NotSupportedException or TargetInvocationException;
}
