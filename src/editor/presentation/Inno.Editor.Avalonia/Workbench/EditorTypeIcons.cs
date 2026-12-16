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
internal sealed class EditorTypeIcons : EditorModule
{
    private readonly EditorFontIcons m_editorFontIcons = new();
    private readonly HashSet<string> m_missing = new(StringComparer.Ordinal);
    private TypeCatalog m_types = null!;
    private EditorTypeIconCatalog m_typeIcons = null!;
    private AssetPipeline m_pipeline = null!;
    private LogRouter m_logs = null!;
    private Logger m_log = default!;
    private EditorIconFonts m_fonts = default!;
    private long m_catalogVersion = -1;
    private long m_assetRevision = -1;
    private long m_registrationRevision = -1;
    private Dictionary<string, EditorIcon> m_custom = new(StringComparer.Ordinal);

    internal long revision => m_typeIcons.revision;

    internal long catalogVersion => m_types.current.version;

    internal long assetRevision => m_pipeline.revision;

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => m_fonts?.Dispose();

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_types = context.services.Get<TypeCatalog>();
        m_typeIcons = context.modules.Get<EditorTypeIconCatalog>();
        m_pipeline = context.services.Get<AssetPipeline>();
        m_logs = context.services.Get<LogRouter>();
        m_log = m_logs.CreateLogger<EditorTypeIcons>();
        m_fonts = new(m_logs.CreateLogger<EditorIconFonts>());
    }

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
            if (!EditorIcon.IsBuiltIn(iconID) && m_missing.Add(iconID))
            {
                m_log.Write(LogLevel.Warn, $"Editor icon '{iconID}' is not registered.");
            }
        }
        return EditorIcon.Resolve(iconID, fallbackID);
    }

    internal EditorIcon GetAssetIcon(AssetPath path)
        => m_pipeline.TryGetInfo(path, out AssetInfo? info) && info is not null
           ? GetTypeIcon(info.stableAssetTypeID)
           : EditorIcon.Resolve(null);

    internal EditorIcon GetTypeIcon(
        Guid id,
        string fallbackID = IconIDs.FILE
    ) => Resolve(m_typeIcons.Get(id), fallbackID);

    private void RefreshCatalog()
    {
        long currentAssetRevision = assetRevision;
        if (m_catalogVersion == catalogVersion && m_assetRevision == currentAssetRevision && m_registrationRevision == revision)
        {
            return;
        }
        using IDisposable operation = m_types.AcquireOperation("Read editor icon types");
        TypeCacheSnapshot catalog = m_types.current;
        m_custom = m_pipeline.isInitialized ? ReadCustomIcons(catalog) : new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        m_fonts.RetireUnused();
        m_catalogVersion = catalog.version;
        m_assetRevision = currentAssetRevision;
        m_registrationRevision = revision;
        m_missing.Clear();
    }

    private Dictionary<string, EditorIcon> ReadCustomIcons(TypeCacheSnapshot catalog)
    {
        var icons = new Dictionary<string, EditorIcon>(StringComparer.Ordinal);
        foreach (var glyph in m_editorFontIcons.Read(m_typeIcons, m_pipeline, catalog))
        {
            if (m_fonts.Read(m_pipeline, glyph.fontID, glyph.fontKey, glyph.id, glyph.text) is { } icon)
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
