using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Inno.Extensibility.Catalogs;

namespace Inno.Extensibility.Types;

/// <summary>
/// Instance-based registry that maps runtime <see cref="Type"/> values to stable and runtime ids.
/// </summary>
internal sealed class TypeIdentityRegistry
{
    private const string GENERATED_STABLE_TYPE_METADATA_KEY = "Inno.StableTypeId";

    // RFC 4122 DNS namespace UUID, used to build deterministic UUIDv5 for auto stable ids.
    private static readonly Guid STABLE_NAMESPACE_GUID = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");

    private readonly StrongBox<int> m_runtimeSequence;
    private readonly Lock m_sync = new();
    private Dictionary<Type, Guid> m_stableByType = [];
    private Dictionary<Guid, Type> m_typeByStable = [];
    private Dictionary<Type, int> m_runtimeByType = [];
    private Dictionary<int, Type> m_typeByRuntime = [];
    private int m_version;

    internal TypeIdentityRegistry()
    {
        lock (AppDomain.CurrentDomain)
        {
            m_runtimeSequence = (StrongBox<int>?)AppContext.GetData(RuntimeTypeIDManager.KEY)
                                ?? RuntimeTypeIDManager.Acquire().state;
        }
    }

    /// <summary>
    /// Gets the scalar measurement or identity associated with the current state.
    /// </summary>
    public int version
    {
        get
        {
            lock (m_sync)
            {
                return m_version;
            }
        }
    }

    /// <summary>
    /// Gets the scalar measurement or identity associated with the current state.
    /// </summary>
    public int stableCount
    {
        get
        {
            lock (m_sync)
            {
                return m_stableByType.Count;
            }
        }
    }

    /// <summary>
    /// Builds a complete candidate lookup from the supplied types before replacing current state.
    /// </summary>
    /// <param name="types">
    /// The active type catalog generation used for extension resolution.
    /// </param>
    /// <param name="previous">
    /// The previous consumed by rebuild; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void Rebuild(
        IEnumerable<TypeCatalogMetadata> types,
        TypeIdentityRegistry? previous
    ) {
        ArgumentNullException.ThrowIfNull(types);

        Dictionary<Type, TypeCatalogMetadata> metadata = types.ToDictionary(static declaration => declaration.type);
        Type[] sourceTypes = metadata.Keys.ToArray();

        var stableByType = new Dictionary<Type, Guid>();
        var typeByStable = new Dictionary<Guid, Type>();
        IReadOnlyDictionary<Assembly, IReadOnlyDictionary<string, GeneratedStableTypeMapping>> mappings = BuildGeneratedMappings(
            sourceTypes
        );

        foreach (Type type in sourceTypes)
        {
            StableTypeIDAttribute? attr = metadata[type].declaredAttributes.OfType<StableTypeIDAttribute>().SingleOrDefault();
            GeneratedStableTypeMapping? mapping = null;
            Guid stableID;
            if (attr is not null)
            {
                if (!Guid.TryParse(attr.id, out stableID))
                {
                    throw new InvalidOperationException(
                        $"Type '{type.FullName}' has invalid StableTypeID '{attr.id}'."
                    );
                }
            }
            else if (mappings.TryGetValue(type.Assembly, out IReadOnlyDictionary<string, GeneratedStableTypeMapping>? assemblyMappings)
                     && assemblyMappings.TryGetValue(type.FullName ?? type.Name, out mapping)
            ) {
                if (!Guid.TryParse(mapping.id, out stableID))
                {
                    throw new InvalidOperationException(
                        $"Type '{type.FullName}' has invalid generated StableTypeID '{mapping.id}'."
                    );
                }
            }
            else
            {
                stableID = CreateDeterministicStableID(type);
            }

            if (!typeByStable.TryAdd(stableID, type))
            {
                Type existing = typeByStable[stableID];
                throw new InvalidOperationException(
                    $"StableTypeID '{stableID}' conflicts between '{existing.FullName}' and '{type.FullName}'."
                );
            }

            stableByType[type] = stableID;
        }

        Type[] orderedTypes = sourceTypes
            .OrderBy(t => t.Assembly.GetName().Name, StringComparer.Ordinal)
            .ThenBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

        Dictionary<Type, int> previousRuntimeByType = [];
        if (previous is not null)
        {
            lock (previous.m_sync)
            {
                previousRuntimeByType = new Dictionary<Type, int>(previous.m_runtimeByType);
            }
        }

        var runtimeByType = new Dictionary<Type, int>(orderedTypes.Length);
        var typeByRuntime = new Dictionary<int, Type>(orderedTypes.Length);
        for (int i = 0; i < orderedTypes.Length; i++)
        {
            Type type = orderedTypes[i];
            int runtimeID;
            if (!previousRuntimeByType.TryGetValue(type, out runtimeID))
            {
                runtimeID = AllocateRuntimeTypeID();
            }

            runtimeByType[type] = runtimeID;
            typeByRuntime[runtimeID] = type;
        }

        lock (m_sync)
        {
            m_stableByType = stableByType;
            m_typeByStable = typeByStable;
            m_runtimeByType = runtimeByType;
            m_typeByRuntime = typeByRuntime;
            m_version = previous?.version + 1 ?? 1;
        }
    }

    /// <summary>
    /// Attempts to get stable type id without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="type">
    /// The type consumed by try get stable type id; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="stableTypeID">
    /// The stable type id consumed by try get stable type id; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetStableTypeID(
        Type type,
        out Guid stableTypeID
    ) {
        ArgumentNullException.ThrowIfNull(type);

        lock (m_sync)
        {
            return m_stableByType.TryGetValue(type, out stableTypeID);
        }
    }

    /// <summary>
    /// Attempts to get type ref without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="type">
    /// The type consumed by try get type ref; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="typeRef">
    /// The type ref consumed by try get type ref; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetTypeRef(
        Type type,
        out TypeRef typeRef
    ) {
        ArgumentNullException.ThrowIfNull(type);

        lock (m_sync)
        {
            if (m_stableByType.TryGetValue(type, out Guid stableID)
                && m_runtimeByType.TryGetValue(type, out int runtimeID)
            ) {
                typeRef = new TypeRef(stableID, runtimeID);
                return true;
            }
        }

        typeRef = default;
        return false;
    }

    /// <summary>
    /// Retrieves the requested type ref value from current authoritative state.
    /// </summary>
    /// <param name="type">
    /// The type consumed by get type ref; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated type ref that represents the completed operation.
    /// </returns>
    public TypeRef GetTypeRef(Type type)
    {
        if (TryGetTypeRef(type, out TypeRef typeRef))
        {
            return typeRef;
        }
        throw new InvalidOperationException($"Type '{type.FullName}' does not belong to this type-cache snapshot.");
    }

    /// <summary>
    /// Attempts to resolve type without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="stableTypeID">
    /// The stable type id consumed by try resolve type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="type">
    /// The type consumed by try resolve type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveType(
        Guid stableTypeID,
        out Type? type
    ) {
        lock (m_sync)
        {
            if (m_typeByStable.TryGetValue(stableTypeID, out Type? resolved))
            {
                type = resolved;
                return true;
            }
        }

        type = null;
        return false;
    }

    /// <summary>
    /// Attempts to resolve type without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="typeRef">
    /// The type ref consumed by try resolve type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="type">
    /// The type consumed by try resolve type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveType(
        TypeRef typeRef,
        out Type? type
    ) {
        lock (m_sync)
        {
            if (typeRef.stableID == Guid.Empty)
            {
                type = null;
                return false;
            }
            if (typeRef.runtimeID > 0
                && m_typeByRuntime.TryGetValue(typeRef.runtimeID, out Type? runtimeType)
                && m_stableByType.TryGetValue(runtimeType, out Guid runtimeStableID)
                && runtimeStableID == typeRef.stableID
            ) {
                type = runtimeType;
                return true;
            }
            if (m_typeByStable.TryGetValue(typeRef.stableID, out Type? stableType))
            {
                type = stableType;
                return true;
            }
        }

        type = null;
        return false;
    }

    /// <summary>
    /// Attempts to get runtime type id without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="type">
    /// The type consumed by try get runtime type id; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="runtimeTypeID">
    /// The runtime type id consumed by try get runtime type id; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetRuntimeTypeID(
        Type type,
        out int runtimeTypeID
    ) {
        ArgumentNullException.ThrowIfNull(type);

        lock (m_sync)
        {
            return m_runtimeByType.TryGetValue(type, out runtimeTypeID);
        }
    }

    /// <summary>
    /// Retrieves the requested or add runtime type id value from current authoritative state.
    /// </summary>
    /// <param name="type">
    /// The type consumed by get or add runtime type id; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    public int GetOrAddRuntimeTypeID(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        lock (m_sync)
        {
            if (m_runtimeByType.TryGetValue(type, out int existing))
            {
                return existing;
            }

            int runtimeID = AllocateRuntimeTypeID();
            m_runtimeByType[type] = runtimeID;
            m_typeByRuntime[runtimeID] = type;
            return runtimeID;
        }
    }

    /// <summary>
    /// Attempts to resolve runtime type without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="runtimeTypeID">
    /// The runtime type id consumed by try resolve runtime type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="type">
    /// The type consumed by try resolve runtime type; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolveRuntimeType(
        int runtimeTypeID,
        out Type? type
    ) {
        lock (m_sync)
        {
            if (m_typeByRuntime.TryGetValue(runtimeTypeID, out Type? resolved))
            {
                type = resolved;
                return true;
            }
        }

        type = null;
        return false;
    }

    /// <summary>
    /// Retrieves the requested stable type map snapshot value from current authoritative state.
    /// </summary>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyDictionary<string, Guid> GetStableTypeMapSnapshot()
    {
        lock (m_sync)
        {
            var snapshot = new SortedDictionary<string, Guid>(StringComparer.Ordinal);
            foreach ((Type type, Guid stableID) in m_stableByType)
            {
                string typeKey = GetTypeLockKey(type);
                snapshot[typeKey] = stableID;
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Retrieves the requested type lock key value from current authoritative state.
    /// </summary>
    /// <param name="type">
    /// The type consumed by get type lock key; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated text representation owned by the caller.
    /// </returns>
    public static string GetTypeLockKey(Type type)
    {
        string assemblyName = type.Assembly.GetName().Name ?? "UnknownAssembly";
        string typeName = type.FullName ?? type.Name;
        return $"{assemblyName}:{typeName}";
    }

    private int AllocateRuntimeTypeID()
    {
        lock (m_runtimeSequence)
        {
            if (m_runtimeSequence.Value == int.MaxValue)
            {
                throw new InvalidOperationException("The process-wide runtime type identity space is exhausted.");
            }
            return ++m_runtimeSequence.Value;
        }
    }

    private static Guid CreateDeterministicStableID(Type type)
    {
        string key = GetTypeLockKey(type);
        return CreateGuidV5(STABLE_NAMESPACE_GUID, key);
    }

    private static IReadOnlyDictionary<Assembly, IReadOnlyDictionary<string, GeneratedStableTypeMapping>>
        BuildGeneratedMappings(IReadOnlyList<Type> sourceTypes)
    {
        var result = new Dictionary<Assembly, IReadOnlyDictionary<string, GeneratedStableTypeMapping>>();
        foreach (IGrouping<Assembly, Type> group in sourceTypes.GroupBy(static type => type.Assembly))
        {
            AssemblyMetadataAttribute[] attributes = group.Key
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Where(static attribute => string.Equals(
                    attribute.Key,
                    GENERATED_STABLE_TYPE_METADATA_KEY,
                    StringComparison.Ordinal
                ))
                .ToArray();
            if (attributes.Length == 0)
            {
                continue;
            }

            Dictionary<string, Type> availableTypes = group.ToDictionary(static type => type.FullName ?? type.Name, StringComparer.Ordinal);
            var mappings = new Dictionary<string, GeneratedStableTypeMapping>(StringComparer.Ordinal);
            foreach (AssemblyMetadataAttribute attribute in attributes)
            {
                GeneratedStableTypeMapping mapping = ParseGeneratedMapping(
                    group.Key.GetName().Name ?? string.Empty,
                    attribute.Value
                );
                if (string.IsNullOrWhiteSpace(mapping.typeName))
                {
                    throw new InvalidOperationException("A generated StableTypeID mapping requires a type name.");
                }
                if (!availableTypes.ContainsKey(mapping.typeName))
                {
                    throw new InvalidOperationException(
                        $"Generated StableTypeID mapping refers to missing type '{mapping.typeName}' "
                        + $"in assembly '{group.Key.GetName().Name}'."
                    );
                }
                if (!mappings.TryAdd(mapping.typeName, mapping))
                {
                    throw new InvalidOperationException(
                        $"Type '{mapping.typeName}' has more than one generated StableTypeID mapping."
                    );
                }
            }
            result.Add(group.Key, mappings);
        }
        return result;
    }

    private static GeneratedStableTypeMapping ParseGeneratedMapping(
        string assemblyName,
        string? value
    ) {
        string[] parts = (value ?? string.Empty).Split('|', 2, StringSplitOptions.None);
        if (parts.Length != 2)
        {
            throw new InvalidOperationException(
                $"Assembly '{assemblyName}' has invalid generated StableTypeID metadata '{value}'."
            );
        }
        return new GeneratedStableTypeMapping(parts[1], parts[0]);
    }

    private static Guid CreateGuidV5(
        Guid namespaceID,
        string name
    ) {
        byte[] ns = namespaceID.ToByteArray();
        SwapGuidByteOrder(ns);

        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        var data = new byte[ns.Length + nameBytes.Length];
        Buffer.BlockCopy(ns, 0, data, 0, ns.Length);
        Buffer.BlockCopy(nameBytes, 0, data, ns.Length, nameBytes.Length);

        byte[] hash = SHA1.HashData(data);
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);

        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        byte[] guidBytes = bytes.ToArray();
        SwapGuidByteOrder(guidBytes);
        return new Guid(guidBytes);
    }

    private static void SwapGuidByteOrder(byte[] guidBytes)
    {
        (guidBytes[0], guidBytes[3]) = (guidBytes[3], guidBytes[0]);
        (guidBytes[1], guidBytes[2]) = (guidBytes[2], guidBytes[1]);
        (guidBytes[4], guidBytes[5]) = (guidBytes[5], guidBytes[4]);
        (guidBytes[6], guidBytes[7]) = (guidBytes[7], guidBytes[6]);
    }

    private sealed record GeneratedStableTypeMapping(
        string typeName,
        string id
    );
}
