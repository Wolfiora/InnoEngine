using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

internal sealed class AssetImporterRegistry : TypeRegistry<AssetImporterRegistry.Snapshot>
{
    private readonly object m_generationSync = new();
    private readonly TypeCatalog m_types;
    private readonly Dictionary<string, long> m_generations = new(StringComparer.Ordinal);
    private Dictionary<string, long>? m_generationRollback;

    internal AssetImporterRegistry(
        TypeCatalog types,
        AuthoringImportTable authoring
    ) : base(types)
    {
        m_types = types;
        this.authoring = authoring;
    }

    internal AuthoringImportTable authoring { get; }

    internal long snapshotVersion
    {
        get
        {
            _ = current;
            return (m_types.current.version << 32) | (uint)authoring.active.generation;
        }
    }

    /// <summary>
    /// Builds a validated result from the current immutable input snapshot.
    /// </summary>
    /// <param name="types">
    /// The active type catalog generation used for extension resolution.
    /// </param>
    /// <returns>
    /// The validated snapshot that represents the completed operation.
    /// </returns>
    protected override Snapshot Build(TypeCacheSnapshot types)
    {
        Type[] discovered = types.GetTypesWithAttribute<AssetImporterAttribute>()
            .Select(typeRef => typeRef.Resolve(types))
            .OrderBy(static value => value.FullName, StringComparer.Ordinal)
            .ToArray();
        (Type type, string id)[] registrations = discovered.Select(static type =>
        {
            if (type.IsAbstract || type.ContainsGenericParameters
                || !typeof(AssetImporter).IsAssignableFrom(type) && !typeof(NativeAssetImporter).IsAssignableFrom(type)
            ) {
                throw new InvalidOperationException(
                    $"Asset importer metadata on '{type.FullName}' requires a concrete asset importer subtype."
                );
            }
            return (type, type.GetCustomAttribute<AssetImporterAttribute>(inherit: false)!.id);
        }).ToArray();
        string? duplicateID = registrations
            .GroupBy(static registration => registration.id, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1)?.Key;
        if (duplicateID is not null)
        {
            throw new InvalidOperationException($"Asset importer id '{duplicateID}' is registered by multiple importers.");
        }

        var byExtension = new Dictionary<string, AssetImporter>(StringComparer.OrdinalIgnoreCase);
        var byID = new Dictionary<string, AssetImporter>(StringComparer.Ordinal);
        var typesByID = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach ((Type type, string importerID) in registrations)
        {
            AssetImporter importer = typeof(NativeAssetImporter).IsAssignableFrom(type)
                                     ? new NativeAssetImport(CreateExtension<NativeAssetImporter>(type))
                                     : CreateExtension<AssetImporter>(type);
            importer.BindImporterID(importerID);
            byID.Add(importerID, importer);
            typesByID.Add(importerID, type);

            foreach (string declaredExtension in importer.supportedExtensions)
            {
                string extension = NormalizeExtension(declaredExtension);
                if (!byExtension.TryAdd(extension, importer))
                {
                    throw new InvalidOperationException(
                        $"Asset extension '{extension}' is registered by both "
                        + $"'{byExtension[extension].GetType().FullName}' and '{type.FullName}'."
                    );
                }
            }
        }

        return new Snapshot(
            byExtension.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            byID.ToFrozenDictionary(StringComparer.Ordinal),
            typesByID.ToFrozenDictionary(StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// Validates and prepares a candidate snapshot before it can become active.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activating; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="candidate">
    /// The candidate consumed by on activating; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivating(
        Snapshot? previous,
        Snapshot candidate
    ) {
        lock (m_generationSync)
        {
            m_generationRollback = new Dictionary<string, long>(m_generations, StringComparer.Ordinal);
            foreach ((string importerID, Type importerType) in candidate.typesByID)
            {
                if (previous is null
                    || !previous.typesByID.TryGetValue(importerID, out Type? previousType)
                    || previousType != importerType
                ) {
                    m_generations[importerID] = m_generations.GetValueOrDefault(importerID) + 1;
                }
            }
        }
    }

    /// <summary>
    /// Restores state retained for the previous snapshot after candidate activation fails.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activation rolled back; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="candidate">
    /// The candidate consumed by on activation rolled back; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivationRolledBack(
        Snapshot? previous,
        Snapshot candidate
    ) {
        lock (m_generationSync)
        {
            if (m_generationRollback is null)
            {
                return;
            }
            m_generations.Clear();
            foreach ((string importerID, long generation) in m_generationRollback)
            {
                m_generations.Add(importerID, generation);
            }
            m_generationRollback = null;
        }
    }

    /// <summary>
    /// Releases previous-generation state after the candidate becomes active.
    /// </summary>
    /// <param name="previous">
    /// The previous consumed by on activation completed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="currentSnapshot">
    /// The current snapshot consumed by on activation completed; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    protected override void OnActivationCompleted(
        Snapshot? previous,
        Snapshot currentSnapshot
    ) {
        lock (m_generationSync)
        {
            m_generationRollback = null;
        }
    }

    /// <summary>
    /// Releases the generation lease retained by an immutable registry snapshot.
    /// </summary>
    /// <param name="snapshot">
    /// The immutable state snapshot consumed by this operation.
    /// </param>
    protected override void DisposeSnapshot(Snapshot snapshot) => DisposeExtensions(snapshot.byID.Values);

    internal IGenerationChange PrepareAuthoring(
        IEnumerable<AuthoringImporter> declarations,
        IAuthoringImportSource source
    ) => authoring.Prepare(declarations, source, current, m_types);

    internal AssetImporter? FindByPath(string relativePath)
    {
        string extension = Path.GetExtension(relativePath).ToLowerInvariant();
        return current.byExtension.GetValueOrDefault(extension) ?? authoring.active.byExtension.GetValueOrDefault(extension);
    }

    internal AssetImporter? FindByID(string importerID)
        => current.byID.GetValueOrDefault(importerID) ?? authoring.active.byID.GetValueOrDefault(importerID);

    internal long GetGeneration(string importerID)
    {
        AuthoringImportTable.Snapshot extensions = authoring.active;
        if (extensions.byID.ContainsKey(importerID))
        {
            return extensions.generation;
        }
        _ = current;
        lock (m_generationSync)
        {
            return m_generations.GetValueOrDefault(importerID);
        }
    }

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            throw new InvalidOperationException("Asset importer extensions cannot be empty.");
        }
        string normalized = extension.Trim().ToLowerInvariant();
        return normalized[0] == '.' ? normalized : "." + normalized;
    }

    internal sealed record Snapshot(
        FrozenDictionary<string, AssetImporter> byExtension,
        FrozenDictionary<string, AssetImporter> byID,
        FrozenDictionary<string, Type> typesByID
    );
}
