using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Icons;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.type-icons")]
internal sealed class EditorTypeIcons(
    TypeCatalog types,
    EditorTypeIconCatalog typeIcons,
    AssetPipeline pipeline,
    LogRouter logs
) : EditorModule
{
    private readonly EditorIcons m_icons = new();
    private readonly EditorFontIcons m_editorFontIcons = new();
    private readonly Logger m_log = logs.CreateLogger<EditorTypeIcons>();
    private readonly EditorIconFonts m_fonts = new(logs.CreateLogger<EditorIconFonts>());
    private readonly HashSet<string> m_missing = new(StringComparer.Ordinal);
    private long m_catalogVersion = -1;
    private long m_assetRevision = -1;
    private long m_registrationRevision = -1;
    private Dictionary<string, EditorIcon> m_custom = new(StringComparer.Ordinal);

    internal long revision => typeIcons.revision;

    internal long catalogVersion => types.current.version;

    internal long assetRevision => pipeline.revision;

    /// <inheritdoc/>
    protected override void OnDispose() => m_fonts.Dispose();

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
            if (!m_icons.IsBuiltIn(iconID) && m_missing.Add(iconID))
            {
                m_log.Write(LogLevel.Warn, $"Editor icon '{iconID}' is not registered.");
            }
        }
        return m_icons.Resolve(iconID, fallbackID);
    }

    internal EditorIcon GetAssetIcon(AssetPath path)
        => pipeline.TryGetInfo(path, out AssetInfo? info) && info is not null
           ? GetTypeIcon(info.stableAssetTypeID)
           : m_icons.Resolve(null);

    internal EditorIcon GetTypeIcon(
        Guid id,
        string fallbackID = IconIDs.FILE
    ) => Resolve(typeIcons.Get(id), fallbackID);

    private void RefreshCatalog()
    {
        long currentAssetRevision = assetRevision;
        if (m_catalogVersion == catalogVersion && m_assetRevision == currentAssetRevision && m_registrationRevision == revision)
        {
            return;
        }
        using IDisposable operation = types.AcquireOperation("Read editor icon types");
        TypeCacheSnapshot catalog = types.current;
        m_custom = pipeline.isInitialized ? ReadCustomIcons(catalog) : new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        m_fonts.RetireUnused();
        m_catalogVersion = catalog.version;
        m_assetRevision = currentAssetRevision;
        m_registrationRevision = revision;
        m_missing.Clear();
    }

    private Dictionary<string, EditorIcon> ReadCustomIcons(TypeCacheSnapshot catalog)
    {
        var icons = new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        foreach (var glyph in m_editorFontIcons.Read(typeIcons, pipeline, catalog))
        {
            if (m_fonts.Read(pipeline, glyph.fontID, glyph.fontKey, glyph.id, glyph.text) is { } icon)
            {
                icons.Add(glyph.id, icon);
            }
            else
            {
                m_log.Write(LogLevel.Warn, $"Font '{glyph.fontID:D}' has no usable glyphs for icon '{glyph.id}'.");
            }
        }
        return icons;
    }
}
