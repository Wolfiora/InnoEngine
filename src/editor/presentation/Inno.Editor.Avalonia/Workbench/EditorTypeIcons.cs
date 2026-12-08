using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Icons;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Text;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.type-icons")]
internal sealed class EditorTypeIcons(
    TypeCatalog types,
    EditorTypeIconCatalog typeIcons,
    AssetPipeline pipeline,
    EditorInteractions interactions,
    LogRouter logs
) : EditorModule
{
    private readonly Logger m_log = logs.CreateLogger<EditorTypeIcons>();
    private readonly EditorIconFonts m_fonts = new(logs.CreateLogger<EditorIconFonts>());
    private readonly HashSet<string> m_missing = new(StringComparer.Ordinal);
    private long m_catalogVersion = -1;
    private long m_assetRevision = -1;
    private Dictionary<string, EditorIcon> m_custom = new(StringComparer.Ordinal);

    internal Guid revision => typeIcons.revision;

    internal long catalogVersion => typeIcons.catalogVersion;

    internal long assetRevision => pipeline.revision;

    /// <inheritdoc/>
    protected override void OnDispose() => m_fonts.Dispose();

    internal IReadOnlyList<EditorIcon> ReadIcons()
    {
        RefreshCatalog();
        return [..EditorIcons.builtInIcons, ..m_custom.Values.OrderBy(static icon => icon.id, StringComparer.Ordinal)];
    }

    internal IReadOnlyList<EditorIconType> ReadTypes() => typeIcons.ReadTypes();

    internal EditorIcon Resolve(
        string? iconID,
        string fallbackID = IconIDs.FILE
    ) {
        RefreshCatalog();
        if (iconID is not null)
        {
            if (m_custom.TryGetValue(iconID, out EditorIcon icon))
            {
                return icon;
            }
            if (!EditorIcons.builtInIcons.Any(icon => icon.id == iconID) && m_missing.Add(iconID))
            {
                m_log.Write(LogLevel.Warn, $"Editor icon '{iconID}' is not registered.");
            }
        }
        return EditorIcons.Resolve(iconID, fallbackID);
    }

    internal EditorIcon GetAssetIcon(AssetPath path)
        => pipeline.TryGetInfo(path, out AssetInfo? info) && info is not null
           ? GetTypeIcon(info.stableAssetTypeID)
           : EditorIcons.Resolve(null);

    internal EditorIcon GetTypeIcon(
        Guid id,
        string fallbackID = IconIDs.FILE
    ) {
        string? iconID = typeIcons.Resolve(id, candidate => Resolve(candidate).id == candidate);
        return Resolve(iconID, fallbackID);
    }

    private void RefreshCatalog()
    {
        if (m_catalogVersion == catalogVersion && m_assetRevision == assetRevision)
        {
            return;
        }
        using IDisposable operation = types.AcquireOperation("Read editor icon types");
        TypeCacheSnapshot catalog = types.current;
        m_custom = pipeline.isInitialized ? ReadCustomIcons(catalog) : new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        m_fonts.RetireUnused();
        m_catalogVersion = catalog.version;
        m_assetRevision = assetRevision;
    }

    private Dictionary<string, EditorIcon> ReadCustomIcons(TypeCacheSnapshot catalog)
    {
        var icons = new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        Guid fontTypeID = catalog.GetTypeRef(typeof(FontAsset)).stableID;
        ScopedAssetLookup visibleAssets = pipeline.ForScope(AssetDeploymentScope.AuthoringOnly);
        List<EditorIconGlyph> glyphs = [];
        interactions.VisitActiveModules<IEditorIconSource>(source =>
        {
            try
            {
                glyphs.AddRange(source.ReadGlyphs());
            }
            catch (Exception exception)
            {
                m_log.Write(LogLevel.Warn, $"Icon source '{source.GetType().FullName}' failed: {exception.Message}");
            }
        });
        foreach (IGrouping<string, EditorIconGlyph> group in glyphs.GroupBy(static glyph => glyph.id, StringComparer.Ordinal))
        {
            EditorIconGlyph declaration = group.First();
            string id = declaration.id;
            int separator = id?.IndexOf(':') ?? -1;
            if (string.IsNullOrWhiteSpace(id) || separator <= 0 || separator == id.Length - 1
                || id.StartsWith("inno:", StringComparison.Ordinal) || group.Skip(1).Any()
                || string.IsNullOrEmpty(declaration.text)
            ) {
                m_log.Write(LogLevel.Warn, $"Icon '{id}' has an invalid or duplicate ID or empty text.");
                continue;
            }
            if (!declaration.font.isValid || !visibleAssets.CanAccess(declaration.font)
                || !pipeline.TryGetInfo(declaration.font, out AssetInfo? info)
                || info is null || info.status != AssetImportStatus.Imported || info.stableAssetTypeID != fontTypeID
            ) {
                m_log.Write(LogLevel.Warn, $"Icon '{id}' requires a visible imported font at '{declaration.font}'.");
                continue;
            }
            if (m_fonts.Read(pipeline, info.persistentID, id, declaration.text) is { } icon)
            {
                icons.Add(id, icon);
            }
            else
            {
                m_log.Write(LogLevel.Warn, $"Font '{declaration.font}' has no usable glyphs for icon '{id}'.");
            }
        }
        return icons;
    }
}
