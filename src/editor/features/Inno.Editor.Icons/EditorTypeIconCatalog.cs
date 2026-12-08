using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Text;

namespace Inno.Editor.Icons;

/// <summary>
/// Registers fixed Editor icons for types and Unicode glyphs from imported font assets.
/// </summary>
/// <remarks>
/// Registers on the Editor thread. Contributions made from a module callback retire when that module stops.
/// </remarks>
[EditorModule("type-icons", order: int.MinValue)]
public sealed class EditorTypeIconCatalog : EditorModule
{
    private readonly TypeCatalog m_types;
    private readonly EditorContext m_context;
    private readonly Dictionary<Guid, Registration<string>> m_typeIcons = [];
    private readonly Dictionary<string, Registration<(Guid fontID, string text)>> m_glyphs = new(StringComparer.Ordinal);

    internal EditorTypeIconCatalog(
        TypeCatalog types,
        EditorContext context
    ) {
        m_types = types;
        m_context = context;
    }

    /// <summary>
    /// Gets the revision of the active icon registrations.
    /// </summary>
    public long revision { get; private set; }

    /// <summary>
    /// Binds a type to its icon ID.
    /// </summary>
    /// <typeparam name="T">
    /// The registered Editor-visible type.
    /// </typeparam>
    /// <param name="id">
    /// A built-in or explicitly registered icon ID.
    /// </param>
    /// <returns>
    /// The binding lease. Dispose it on the Editor thread when the registering module stops.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The type is unavailable in the active generation or already has an icon binding.
    /// </exception>
    public IDisposable Register<T>(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Guid typeID = types.GetTypeRef(typeof(T)).stableID;
        if (m_typeIcons.ContainsKey(typeID))
        {
            throw new InvalidOperationException($"Type '{typeof(T).FullName}' already has an Editor icon.");
        }
        return Register(m_typeIcons, typeID, id);
    }

    /// <summary>
    /// Removes the calling module's binding for a type.
    /// </summary>
    /// <typeparam name="T">
    /// The bound Editor-visible type.
    /// </typeparam>
    /// <returns>
    /// Whether the calling module owned a binding that was removed.
    /// </returns>
    public bool Unregister<T>()
        => types.TryGetTypeRef(typeof(T), out TypeRef type) && Unregister(m_typeIcons, type.stableID);

    /// <summary>
    /// Removes the calling module's glyph binding.
    /// </summary>
    /// <param name="id">
    /// The namespaced icon ID.
    /// </param>
    /// <returns>
    /// Whether the calling module owned a glyph that was removed.
    /// </returns>
    public bool UnregisterGlyph(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Unregister(m_glyphs, id);
    }

    /// <summary>
    /// Binds an icon ID to Unicode text in an imported Editor font.
    /// </summary>
    /// <param name="id">
    /// The globally unique namespaced icon ID outside the reserved inno namespace.
    /// </param>
    /// <param name="font">
    /// The imported authoring font asset. Only its persistent identity is retained.
    /// </param>
    /// <param name="text">
    /// The Unicode text selecting the glyph in the font.
    /// </param>
    /// <returns>
    /// The glyph lease. An update by the same module retains the existing lease.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The icon ID or glyph text is invalid, or the font has no persistent authoring identity.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A different module owns the icon ID.
    /// </exception>
    public IDisposable RegisterGlyph(
        string id,
        FontAsset font,
        string text
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        int separator = id.IndexOf(':');
        if (separator <= 0 || separator == id.Length - 1 || separator != id.LastIndexOf(':')
            || id.StartsWith("inno:", StringComparison.OrdinalIgnoreCase) || id.Any(char.IsWhiteSpace)
        ) {
            throw new ArgumentException("A non-reserved namespaced icon ID is required.", nameof(id));
        }
        Guid fontID = font.identity.persistentID;
        if (fontID == Guid.Empty || AssetScopeRules.ReadPathScope(font.assetPath) != AssetDeploymentScope.AuthoringOnly)
        {
            throw new ArgumentException("An authoring font with a persistent asset identity is required.", nameof(font));
        }
        if (!m_glyphs.TryGetValue(id, out Registration<(Guid fontID, string text)>? existing))
        {
            return Register(m_glyphs, id, (fontID, text));
        }
        if (existing.owner is null || !ReferenceEquals(existing.owner, m_context.callbackModule))
        {
            throw new InvalidOperationException($"Editor icon '{id}' already has a glyph registration.");
        }
        if (existing.value != (fontID, text))
        {
            existing.value = (fontID, text);
            revision++;
        }
        return existing;
    }

    /// <summary>
    /// Gets the explicitly registered icon ID for an active type.
    /// </summary>
    /// <typeparam name="T">
    /// The type to look up.
    /// </typeparam>
    /// <returns>
    /// The registered icon ID, or null when the type has no active binding.
    /// </returns>
    public string? Get<T>() => types.TryGetTypeRef(typeof(T), out TypeRef type) ? Get(type.stableID) : null;

    /// <summary>
    /// Gets the explicitly registered icon ID for a stable type identity.
    /// </summary>
    /// <param name="typeID">
    /// The displayed type's stable ID.
    /// </param>
    /// <returns>
    /// The registered icon ID, or null when the type has no active binding.
    /// </returns>
    public string? Get(Guid typeID) => m_typeIcons.GetValueOrDefault(typeID)?.value;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        context.moduleStopped += RemoveOwned;
        _ = Register<SceneAsset>(IconIDs.SCENE);
        _ = Register<GameScene>(IconIDs.SCENE);
        _ = Register<GameObject>(IconIDs.OBJECT);
        _ = Register<GameComponent>(IconIDs.COMPONENT);
        _ = Register<GameSystem>(IconIDs.COMPONENT);
        _ = Register<Transform>(IconIDs.TRANSFORM);
        _ = Register<PrefabAsset>(IconIDs.OBJECT);
        _ = Register<ShaderAsset>(IconIDs.SHADER);
        _ = Register<TextureAsset>(IconIDs.IMAGE);
        _ = Register<MaterialAsset>(IconIDs.MATERIAL);
        _ = Register<FontAsset>(IconIDs.FONT);
        _ = Register<ScriptAssemblyDefinitionAsset>(IconIDs.CODE);
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        context.moduleStopped -= RemoveOwned;
        foreach (Registration<string> binding in m_typeIcons.Values.ToArray())
        {
            binding.Dispose();
        }
        foreach (Registration<(Guid fontID, string text)> glyph in m_glyphs.Values.ToArray())
        {
            glyph.Dispose();
        }
    }

    internal IEnumerable<(string id, Guid fontID, string text)> ReadGlyphs()
        => m_glyphs.Select(static entry => (entry.Key, entry.Value.value.fontID, entry.Value.value.text));

    private TypeCacheSnapshot types => m_context.callbackTypes ?? m_types.current;

    private IDisposable Register<TKey, TValue>(
        Dictionary<TKey, Registration<TValue>> registrations,
        TKey key,
        TValue value
    ) where TKey : notnull
    {
        var registration = new Registration<TValue>(m_context.callbackModule, value, () =>
        {
            _ = registrations.Remove(key);
            revision++;
        });
        registrations.Add(key, registration);
        revision++;
        return registration;
    }

    private bool Unregister<TKey, TValue>(
        Dictionary<TKey, Registration<TValue>> registrations,
        TKey key
    ) where TKey : notnull
    {
        if (!registrations.TryGetValue(key, out Registration<TValue>? registration)
            || !ReferenceEquals(registration.owner, m_context.callbackModule)
        ) {
            return false;
        }
        registration.Dispose();
        return true;
    }

    private void RemoveOwned(EditorModule owner)
    {
        foreach (Registration<string> binding in m_typeIcons.Values.Where(item => ReferenceEquals(item.owner, owner)).ToArray())
        {
            binding.Dispose();
        }
        foreach (Registration<(Guid fontID, string text)> glyph in m_glyphs.Values
            .Where(item => ReferenceEquals(item.owner, owner))
            .ToArray()
        ) {
            glyph.Dispose();
        }
    }

    private sealed class Registration<TValue>(
        EditorModule? owner,
        TValue initialValue,
        Action release
    ) : IDisposable
    {
        private Action? m_release = release;

        /// <inheritdoc/>
        public void Dispose()
        {
            Action? action = m_release;
            m_release = null;
            owner = null;
            action?.Invoke();
        }

        internal EditorModule? owner { get; private set; } = owner;

        internal TValue value { get; set; } = initialValue;
    }
}
