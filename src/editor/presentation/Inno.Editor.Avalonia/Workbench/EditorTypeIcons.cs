using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Text;

namespace Inno.Editor.Avalonia;

[EditorModule("avalonia.type-icons")]
internal sealed class EditorTypeIcons(
    TypeCatalog types,
    EditorSettings settings,
    AssetPipeline pipeline,
    EditorInteractions interactions,
    LogRouter logs
) : EditorModule
{
    private static readonly Dictionary<Type, EditorTypeIconAttribute> BUILT_IN_TYPES = typeof(BuiltInTypeIcons)
        .GetCustomAttributes<EditorTypeIconAttribute>()
        .ToDictionary(static declaration => declaration.targetType);

    private readonly Logger m_log = logs.CreateLogger<EditorTypeIcons>();
    private readonly EditorIconFonts m_fonts = new(logs.CreateLogger<EditorIconFonts>());
    private readonly HashSet<string> m_missing = new(StringComparer.Ordinal);
    private Guid m_revision;
    private long m_catalogVersion = -1;
    private long m_assetRevision = -1;
    private Dictionary<string, EditorIcon> m_custom = new(StringComparer.Ordinal);
    private Dictionary<Guid, string> m_overrides = [];
    private Dictionary<Guid, string> m_defaults = [];
    private Dictionary<Guid, Guid> m_settingAliases = [];
    private EditorIconType[] m_iconTypes = [];

    internal Guid revision => settings.revision;

    internal long catalogVersion => types.current.version;

    internal long assetRevision => pipeline.revision;

    /// <inheritdoc/>
    protected override void OnDispose() => m_fonts.Dispose();

    internal IReadOnlyList<EditorIcon> ReadIcons()
    {
        RefreshCatalog();
        return [..EditorIcons.builtInIcons, ..m_custom.Values.OrderBy(static icon => icon.id, StringComparer.Ordinal)];
    }

    internal IReadOnlyList<EditorIconType> ReadTypes()
    {
        RefreshCatalog();
        return m_iconTypes;
    }

    internal EditorIcon Resolve(
        string? iconID,
        string fallbackID = IconIDs.C_FILE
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
        string fallbackID = IconIDs.C_FILE
    ) {
        RefreshCatalog();
        if (m_revision != settings.revision)
        {
            m_overrides = AssetIconSetting.Read(settings.Get(AssetIconSetting.C_PATH));
            m_revision = settings.revision;
        }
        if (m_overrides.TryGetValue(m_settingAliases.GetValueOrDefault(id, id), out string? overrideID))
        {
            EditorIcon custom = Resolve(overrideID, fallbackID);
            if (custom.id == overrideID)
            {
                return custom;
            }
        }
        return Resolve(m_defaults.GetValueOrDefault(id), fallbackID);
    }

    private void RefreshCatalog()
    {
        if (m_catalogVersion == catalogVersion && m_assetRevision == assetRevision)
        {
            return;
        }
        using IDisposable operation = types.AcquireOperation("Read editor icon types");
        TypeCacheSnapshot catalog = types.current;
        var defaults = new Dictionary<Guid, string>();
        var aliases = new Dictionary<Guid, Guid>();
        List<EditorIconType> iconTypes = [];
        foreach (TypeRef typeRef in catalog.GetSubTypesOf<AssetObject>().Concat(catalog.GetSubTypesOf<EngineObject>()))
        {
            Type type = typeRef.Resolve(catalog);
            if (type.IsAbstract || type.ContainsGenericParameters
                || type == typeof(MissingGameComponent) || type == typeof(MissingGameSystem)
            ) {
                continue;
            }

            string iconID = catalog.GetAttribute<IconAttribute>(typeRef, inherit: false)?.iconID ?? GetBuiltInDefault(type);
            defaults.Add(typeRef.stableID, iconID);
            if (BUILT_IN_TYPES.TryGetValue(type, out EditorTypeIconAttribute? declaration)
                && declaration.settingsType is { } settingsType
            ) {
                aliases.Add(typeRef.stableID, catalog.GetTypeRef(settingsType).stableID);
            }
            else
            {
                iconTypes.Add(new EditorIconType(typeRef.stableID, type.Name, type.FullName ?? type.Name, iconID));
            }
        }
        m_iconTypes = iconTypes
            .OrderBy(static type => type.name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static type => type.fullName, StringComparer.Ordinal)
            .ThenBy(static type => type.id)
            .ToArray();
        m_defaults = defaults;
        m_settingAliases = aliases;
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

    private static string GetBuiltInDefault(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            if (BUILT_IN_TYPES.TryGetValue(current, out EditorTypeIconAttribute? declaration))
            {
                return declaration.iconID;
            }
        }
        return typeof(AssetObject).IsAssignableFrom(type) ? IconIDs.C_FILE : IconIDs.C_OBJECT;
    }
}
