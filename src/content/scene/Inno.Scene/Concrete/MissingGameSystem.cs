using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Extensibility.Types;

namespace Inno.Scene;

/// <summary>
/// Preserves the identity, order, and serialized state of a scene system whose managed type is unavailable.
/// </summary>
/// <remarks>
/// The scene serializer and script reload pipeline create this placeholder automatically. It remains disabled
/// and does not retain the unavailable managed <see cref="Type"/> or its collectible assembly load context.
/// </remarks>
[StableTypeID("99342f4e-fb2e-49f9-a6a4-3f4e59d23457")]
[AllowMultipleSystem]
public sealed class MissingGameSystem : GameSystem
{
    private byte[] m_serializedState;
    private AssetDependency[] m_dependencies;

    private IReadOnlyDictionary<Guid, Guid> m_referenceAliases = new Dictionary<Guid, Guid>();

    internal MissingGameSystem(
        TypeRef missingType,
        string missingTypeName,
        ReadOnlySpan<byte> serializedState,
        IReadOnlyList<AssetDependency>? dependencies = null
    ) {
        if (missingType.stableID == Guid.Empty)
        {
            throw new ArgumentException("The missing system type identity cannot be empty.", nameof(missingType));
        }
        this.missingType = missingType;
        this.missingTypeName = string.IsNullOrWhiteSpace(missingTypeName)
                               ? missingType.stableID.ToString("D")
                               : missingTypeName;
        m_serializedState = serializedState.ToArray();
        m_dependencies = dependencies?.ToArray() ?? [];
        this.enabled = false;
    }

    /// <summary>
    /// Gets the logical identity of the unavailable system type.
    /// </summary>
    public TypeRef missingType { get; }

    /// <summary>
    /// Gets the last known managed type name for diagnostics and editor presentation.
    /// </summary>
    public string missingTypeName { get; }

    /// <summary>
    /// Copies the serialized properties for a versioned authoring query.
    /// </summary>
    /// <returns>
    /// Detached property bytes, excluding dependencies and reference aliases.
    /// </returns>
    public byte[] CaptureSerializedState() => (byte[])m_serializedState.Clone();

    /// <summary>
    /// Replaces properties after an authorized document edit while preserving references and identity.
    /// </summary>
    /// <param name="properties">
    /// Complete validated properties returned by the active authoring generation.
    /// </param>
    public void ReplaceSerializedState(ReadOnlySpan<byte> properties) => m_serializedState = properties.ToArray();

    internal IReadOnlyDictionary<Guid, Guid> referenceAliases => m_referenceAliases;

    internal IReadOnlyList<AssetDependency> dependencies => m_dependencies;

    internal void RestorePresentation(
        byte[] properties,
        AssetDependency[] dependencies
    ) {
        m_serializedState = properties;
        m_dependencies = dependencies;
    }

    internal void RestoreState(SceneElementState state)
    {
        byte[] properties = state.properties.ToArray();
        AssetDependency[] dependencies = state.GetDependencies();
        IReadOnlyDictionary<Guid, Guid> aliases = state.GetAliases();
        m_serializedState = properties;
        m_dependencies = dependencies;
        m_referenceAliases = aliases;
    }

    internal void SetReferenceAliases(IReadOnlyDictionary<Guid, Guid> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        m_referenceAliases = aliases;
    }
}
