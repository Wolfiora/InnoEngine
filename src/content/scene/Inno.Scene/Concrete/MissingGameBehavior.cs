using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Extensibility.Types;

namespace Inno.Scene;

/// <summary>
/// Preserves the identity, order, and serialized state of a component whose managed type is unavailable.
/// </summary>
/// <remarks>
/// The scene serializer and script reload pipeline create this placeholder automatically. It does not retain
/// the unavailable managed <see cref="Type"/> or any object from its collectible assembly load context.
/// </remarks>
[StableTypeID("5f53a311-d54f-4ad1-9f2d-a9bd0da90844")]
[AllowMultipleComponent]
public sealed class MissingGameBehavior : GameBehavior
{
    private byte[] m_serializedState;
    private AssetDependency[] m_dependencies;
    private ulong? m_serializationRevision = 0;

    private IReadOnlyDictionary<Guid, Guid> m_referenceAliases = new Dictionary<Guid, Guid>();

    internal MissingGameBehavior(
        TypeRef missingType,
        string missingTypeName,
        ReadOnlySpan<byte> serializedState,
        IReadOnlyList<AssetDependency>? dependencies = null
    ) {
        if (missingType.stableID == Guid.Empty)
        {
            throw new ArgumentException("The missing component type identity cannot be empty.", nameof(missingType));
        }
        this.missingType = missingType;
        this.missingTypeName = string.IsNullOrWhiteSpace(missingTypeName)
                               ? missingType.stableID.ToString("D")
                               : missingTypeName;
        m_serializedState = serializedState.ToArray();
        m_dependencies = dependencies?.ToArray() ?? [];
        enabled = false;
    }

    /// <summary>
    /// Gets the logical identity of the unavailable component type.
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
    public void ReplaceSerializedState(ReadOnlySpan<byte> properties)
    {
        m_serializedState = properties.ToArray();
        AdvanceCaptureRevision();
    }

    internal ulong? captureRevision => m_serializationRevision;

    internal IReadOnlyDictionary<Guid, Guid> referenceAliases => m_referenceAliases;

    internal IReadOnlyList<AssetDependency> dependencies => m_dependencies;

    internal void RestorePresentation(
        byte[] properties,
        AssetDependency[] dependencies
    ) {
        m_serializedState = properties;
        m_dependencies = dependencies;
        AdvanceCaptureRevision();
    }

    internal void RestoreState(SceneElementState state)
    {
        byte[] properties = state.properties.ToArray();
        AssetDependency[] dependencies = state.GetDependencies();
        IReadOnlyDictionary<Guid, Guid> aliases = state.GetAliases();
        m_serializedState = properties;
        m_dependencies = dependencies;
        m_referenceAliases = aliases;
        AdvanceCaptureRevision();
    }

    internal void SetReferenceAliases(IReadOnlyDictionary<Guid, Guid> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        m_referenceAliases = aliases;
    }

    private void AdvanceCaptureRevision()
    {
        if (m_serializationRevision is { } revision)
        {
            m_serializationRevision = revision == ulong.MaxValue ? null : revision + 1;
        }
    }
}
