using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Text;
using Inno.UI;

namespace Inno.Editor.Icons;

/// <summary>
/// Resolves declared Editor icons and registers Unicode glyphs from imported font assets.
/// </summary>
/// <remarks>
/// Use on the Editor thread. Glyph registrations made from a module callback retire when that module stops.
/// </remarks>
[EditorModule("type-icons", order = int.MinValue)]
public sealed partial class EditorTypeIconCatalog : EditorModule, IEditorIconModuleFactory
{
    private readonly List<IconModule> m_project = [];
    private readonly AssetScopeRules m_assetScopeRules = new();
    private readonly Dictionary<string, Registration> m_glyphs = new(StringComparer.Ordinal);
    private TypeCatalog m_types = default!;
    private EditorContext m_context = default!;
    private Dictionary<Guid, string> m_typeIcons = [];
    private long m_typeVersion = -1;

    /// <summary>
    /// Gets the revision of the active font glyph registrations.
    /// </summary>
    public long revision { get; private set; }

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
        if (!m_glyphs.TryGetValue(id, out Registration registration)
            || !ReferenceEquals(registration.owner, m_context.callbackModule)
        ) {
            return false;
        }
        m_glyphs.Remove(id);
        revision++;
        return true;
    }

    /// <summary>
    /// Binds an icon ID to Unicode text in an imported Editor font.
    /// Re-registering the ID from the same module updates its glyph.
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
    /// <exception cref="ArgumentException">
    /// The icon ID or glyph text is invalid, or the font has no persistent authoring identity.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A different module owns the icon ID.
    /// </exception>
    /// <remarks>
    /// Use <see cref="UnregisterGlyph"/> to remove a glyph before its owning module stops.
    /// </remarks>
    public void RegisterGlyph(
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
        if (fontID == Guid.Empty || m_assetScopeRules.ReadPathScope(font.assetPath) != AssetDeploymentScope.AuthoringOnly)
        {
            throw new ArgumentException("An authoring font with a persistent asset identity is required.", nameof(font));
        }
        EditorModule? owner = m_context.callbackModule;
        if (m_glyphs.TryGetValue(id, out Registration existing))
        {
            if (existing.owner is null || !ReferenceEquals(existing.owner, owner))
            {
                throw new InvalidOperationException($"Editor icon '{id}' already has a glyph registration.");
            }
            if (existing.fontID == fontID && existing.text == text)
            {
                return;
            }
        }
        m_glyphs[id] = new Registration(owner, fontID, text);
        revision++;
    }

    /// <summary>
    /// Gets the declared or built-in icon ID for an active type.
    /// </summary>
    /// <typeparam name="T">
    /// The type to look up.
    /// </typeparam>
    /// <returns>
    /// The icon ID, or null when the active type has no icon.
    /// </returns>
    public string? Get<T>()
    {
        TypeCacheSnapshot snapshot = types;
        return snapshot.TryGetTypeRef(typeof(T), out TypeRef type) ? Get(type.stableID, snapshot) : null;
    }

    /// <summary>
    /// Gets the declared or built-in icon ID for a stable type identity.
    /// </summary>
    /// <param name="typeID">
    /// The displayed type's stable ID.
    /// </param>
    /// <returns>
    /// The icon ID, or null when the type is unavailable or has no icon.
    /// </returns>
    public string? Get(Guid typeID) => m_project.LastOrDefault(item => item.typeID == typeID)?.id ?? Get(typeID, types);

    /// <inheritdoc/>
    EditorModule IEditorIconModuleFactory.CreateIconModule(
        Guid typeID,
        string id,
        string text,
        int version
    ) {
        if (typeID == Guid.Empty || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(id)
            || !id.Contains(':') || id.StartsWith("inno:", StringComparison.OrdinalIgnoreCase)
            || m_glyphs.ContainsKey(id)
        ) {
            throw new InvalidOperationException("Invalid project icon declaration.");
        }
        return new IconModule { typeID = typeID, id = id, text = text, version = version };
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        TypeCatalog types = context.services.Get<TypeCatalog>();
        m_types = types;
        m_context = context;
        context.moduleStopped += RemoveOwned;
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        context.moduleStopped -= RemoveOwned;
        revision += m_glyphs.Count;
        m_glyphs.Clear();
    }

    internal IEnumerable<(string id, Guid fontID, string text)> ReadGlyphs()
        => m_glyphs.Select(static entry => (entry.Key, entry.Value.fontID, entry.Value.text))
            .Concat(
                m_project.Where(static item => item.font is not null)
                    .Select(static item => (item.id, item.font!.identity.persistentID, item.text))
            );

    private TypeCacheSnapshot types => m_context.callbackTypes ?? m_types.current;

    private string? Get(
        Guid typeID,
        TypeCacheSnapshot snapshot
    ) {
        if (m_typeVersion != snapshot.version)
        {
            m_typeIcons = ReadTypeIcons(snapshot);
            m_typeVersion = snapshot.version;
        }
        return m_typeIcons.GetValueOrDefault(typeID);
    }

    private void RemoveOwned(EditorModule owner)
    {
        string[] ids = m_glyphs.Where(entry => ReferenceEquals(entry.Value.owner, owner))
            .Select(static entry => entry.Key)
            .ToArray();
        foreach (string id in ids)
        {
            m_glyphs.Remove(id);
            revision++;
        }
    }

    private static Dictionary<Guid, string> ReadTypeIcons(TypeCacheSnapshot snapshot)
    {
        Dictionary<Guid, string> icons = [];
        AddBuiltIn<SceneAsset>(IconIDs.SCENE);
        AddBuiltIn<GameScene>(IconIDs.SCENE);
        AddBuiltIn<GameObject>(IconIDs.OBJECT);
        AddBuiltIn<GameComponent>(IconIDs.COMPONENT);
        AddBuiltIn<GameSystem>(IconIDs.SYSTEM);
        AddBuiltIn<Transform>(IconIDs.TRANSFORM);
        AddBuiltIn<PrefabAsset>(IconIDs.PREFAB);
        AddBuiltIn<GeometryAsset>(IconIDs.GEOMETRY);
        AddBuiltIn<ShaderAsset>(IconIDs.SHADER);
        AddBuiltIn<ShaderFunctionAsset>(IconIDs.SHADER_FUNCTION);
        AddBuiltIn<RenderPipelineAsset>(IconIDs.RENDER_PIPELINE);
        AddBuiltIn<TextureAsset>(IconIDs.TEXTURE);
        AddBuiltIn<MaterialAsset>(IconIDs.MATERIAL);
        AddBuiltIn<AnimationClipAsset>(IconIDs.ANIMATION_CLIP);
        AddBuiltIn<AnimationAsset>(IconIDs.ANIMATION);
        AddBuiltIn<AudioClipAsset>(IconIDs.AUDIO);
        AddBuiltIn<AudioMixerAsset>(IconIDs.AUDIO_MIXER);
        AddBuiltIn<UIDocumentAsset>(IconIDs.UI_DOCUMENT);
        AddBuiltIn<FontAsset>(IconIDs.FONT);
        AddBuiltIn<ScriptSourceAsset>(IconIDs.SCRIPT);
        AddBuiltIn<ScriptAssemblyDefinitionAsset>(IconIDs.SCRIPT_ASSEMBLY);
        AddBuiltIn<TextAsset>(IconIDs.TEXT);
        AddBuiltIn<BinaryAsset>(IconIDs.BINARY);
        foreach (TypeRef type in snapshot.GetTypesWithAttribute<IconAttribute>())
        {
            if (snapshot.GetAttribute<IconAttribute>(type, inherit: false) is { } icon)
            {
                icons[type.stableID] = icon.iconID;
            }
        }
        return icons;

        void AddBuiltIn<T>(string id)
        {
            if (snapshot.TryGetTypeRef(typeof(T), out TypeRef type))
            {
                icons.Add(type.stableID, id);
            }
        }
    }

    private readonly record struct Registration(
        EditorModule? owner,
        Guid fontID,
        string text
    );

    private sealed partial class IconModule : EditorModule
    {
        private EditorTypeIconCatalog m_catalog = null!;

        /// <summary>
        /// Gets or sets the authoring font selected in module configuration.
        /// </summary>
        [SerializableProperty]
        public FontAsset? font { get; set; }

        /// <summary>
        /// Gets the declaration version.
        /// </summary>
        [SerializableProperty(PropertyVisibility.Readonly)]
        public int version { get; set; }

        internal Guid typeID { get; init; }
        internal string id { get; init; } = null!;
        internal string text { get; init; } = null!;

        /// <inheritdoc/>
        protected override void OnStart(EditorContext context)
        {
            m_catalog = context.modules.Get<EditorTypeIconCatalog>();
            m_catalog.m_project.Add(this);
            m_catalog.revision++;
        }

        /// <inheritdoc/>
        protected override void OnStop(EditorContext context)
        {
            m_catalog.m_project.Remove(this);
            m_catalog.revision++;
        }

        /// <inheritdoc/>
        protected override void OnConfigurationChanged(EditorContext context) => m_catalog.revision++;
    }
}
