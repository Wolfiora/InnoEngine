using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Settings;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Icons;

/// <summary>
/// Resolves type icon IDs for the current project and type catalog.
/// </summary>
/// <param name="types">
/// The editor's active type catalog.
/// </param>
/// <param name="settings">
/// The project's editor settings.
/// </param>
[EditorModule("type-icons")]
public sealed class EditorTypeIconCatalog(
    TypeCatalog types,
    EditorSettings settings
) : EditorModule
{
    private Guid m_revision;
    private long m_catalogVersion = -1;
    private IReadOnlyDictionary<Guid, string> m_overrides = new Dictionary<Guid, string>();
    private Dictionary<Guid, string> m_defaults = [];
    private Dictionary<Guid, Guid> m_settingAliases = [];
    private EditorIconType[] m_iconTypes = [];

    /// <summary>
    /// Gets the project settings revision that determines the active overrides.
    /// </summary>
    public Guid revision => settings.revision;

    /// <summary>
    /// Gets the current type generation.
    /// </summary>
    public long catalogVersion => types.current.version;

    /// <summary>
    /// Reads the configurable types from the current catalog.
    /// </summary>
    /// <returns>
    /// The types in display order with stable settings identities.
    /// </returns>
    public IReadOnlyList<EditorIconType> ReadTypes()
    {
        RefreshTypes();
        return m_iconTypes;
    }

    /// <summary>
    /// Resolves the first available icon ID for the type, starting with the project override.
    /// </summary>
    /// <param name="id">
    /// The stable identity of the displayed type.
    /// </param>
    /// <param name="isAvailable">
    /// Checks whether an icon ID can be displayed by the caller.
    /// </param>
    /// <returns>
    /// The resolved icon ID, or null when the caller's generic fallback is needed.
    /// </returns>
    public string? Resolve(
        Guid id,
        Predicate<string> isAvailable
    ) {
        ArgumentNullException.ThrowIfNull(isAvailable);
        RefreshTypes();
        if (m_revision != settings.revision)
        {
            m_overrides = AssetIconSetting.Read(settings.Get(AssetIconSetting.C_PATH));
            m_revision = settings.revision;
        }
        if (m_overrides.TryGetValue(m_settingAliases.GetValueOrDefault(id, id), out string? overrideID) && isAvailable(overrideID))
        {
            return overrideID;
        }
        return m_defaults.TryGetValue(id, out string? defaultID) && isAvailable(defaultID) ? defaultID : null;
    }

    private void RefreshTypes()
    {
        if (m_catalogVersion == catalogVersion)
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
            if (BuiltInTypeIcons.SETTING_TYPES.TryGetValue(type, out Type? settingsType))
            {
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
        m_catalogVersion = catalog.version;
    }

    private static string GetBuiltInDefault(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            if (BuiltInTypeIcons.DEFAULTS.TryGetValue(current, out string? iconID))
            {
                return iconID;
            }
        }
        return typeof(AssetObject).IsAssignableFrom(type) ? IconIDs.FILE : IconIDs.OBJECT;
    }
}
