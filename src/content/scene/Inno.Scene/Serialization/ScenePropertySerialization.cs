using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Scene;

/// <summary>
/// Captures and restores individual scene-object properties while preserving scene reference identities.
/// </summary>
/// <remarks>
/// Each operation borrows its owning Core identity domain and resolves current references within that scene.
/// Property access does not enumerate unrelated scene objects. Complete graph and prefab operations keep
/// their explicit frozen local-identity boundaries. Asset references retain the supplied resolver context.
/// </remarks>
public sealed class ScenePropertySerialization
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    /// <summary>
    /// Reads selected members of a detached component or system against its current scene identities.
    /// </summary>
    /// <param name="owner">
    /// Live component or system owning the state.
    /// </param>
    /// <param name="state">
    /// Independently encoded member snapshots.
    /// </param>
    /// <param name="types">
    /// Supported declarations from the active generation.
    /// </param>
    /// <param name="serialization">
    /// Registry owning scene reference converters.
    /// </param>
    /// <param name="assets">
    /// Resolver for assets visible in the current scene.
    /// </param>
    /// <returns>
    /// Values borrowing references from the current scene.
    /// </returns>
    public IReadOnlyDictionary<string, object?> ReadDetachedProperties(
        EngineObject owner,
        ReadOnlySpan<byte> state,
        IReadOnlyDictionary<string, Type> types,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        using IDisposable references = CreateReferences(ResolveScene(owner)).Enter();
        return serialization.ReadDetachedProperties(state, types, m_assetSerializationContext.Create(assets));
    }

    /// <summary>
    /// Applies validated script properties and refreshes the asset references used by history and scene publication.
    /// </summary>
    /// <param name="owner">
    /// Detached component or system in its owning scene.
    /// </param>
    /// <param name="state">
    /// Complete property snapshot for the replacement.
    /// </param>
    /// <param name="types">
    /// Property types known to the active editor generation.
    /// </param>
    /// <param name="serialization">
    /// Registry providing the current asset and object converters.
    /// </param>
    /// <param name="assets">
    /// Reference resolver for the current scene.
    /// </param>
    /// <param name="assetTypes">
    /// Complete opaque field dependencies from the script owner, or null if opaque references have not been recomputed.
    /// </param>
    /// <param name="preserveDependencies">
    /// Retains dependencies of opaque fields retired from the active declaration.
    /// </param>
    public void ApplyDetachedProperties(
        EngineObject owner,
        ReadOnlySpan<byte> state,
        IReadOnlyDictionary<string, Type> types,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets,
        IReadOnlyDictionary<Guid, Guid>? assetTypes = null,
        bool preserveDependencies = false
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        IReadOnlyList<AssetDependency> previous = owner switch
        {
            MissingGameBehavior component => component.dependencies,
            MissingGameSystem system => system.dependencies,
            _ => throw new ArgumentException("The target must be a detached script element.", nameof(owner))
        };

        using IDisposable references = CreateReferences(ResolveScene(owner)).Enter();
        var dependencies = new AssetDependencyCollection();
        SerializationContext context = m_assetSerializationContext.Create(assets, dependencies);
        IReadOnlyDictionary<string, object?> values = serialization.ReadDetachedProperties(state, types, context);
        if (preserveDependencies || (assetTypes is null && values.Count != serialization.DecodePropertySnapshots(state).Count))
        {
            // Opaque plugin members can still own references the host cannot rediscover.
            foreach (AssetDependency dependency in previous)
            {
                dependencies.Add(dependency);
            }
        }
        foreach ((string name, object? value) in values)
        {
            if (value is AssetObject)
            {
                _ = serialization.EncodeDetachedProperty(name, types[name], value, context);
            }
        }
        if (assetTypes is not null)
        {
            foreach ((Guid id, Guid stableType) in assetTypes)
            {
                AssetObject asset = assets.Resolve(id, stableType, string.Empty, typeof(AssetObject), "$editor");
                if (asset.isMissing)
                {
                    throw new InvalidOperationException("The converted property references an unavailable asset.");
                }
                dependencies.Add(new AssetDependency(id, new Inno.Extensibility.Types.TypeRef(stableType), asset.assetPath.ToString()));
            }
        }
        AssetDependency[] current = [.. dependencies.dependencies];
        if (owner is MissingGameBehavior behavior)
        {
            behavior.RestorePresentation(state.ToArray(), current);
        }
        else
        {
            ((MissingGameSystem)owner).RestorePresentation(state.ToArray(), current);
        }
    }

    /// <summary>
    /// Replaces a single detached member while preserving unrelated serialized bytes.
    /// </summary>
    /// <param name="owner">
    /// Live scene element defining the reference scope.
    /// </param>
    /// <param name="state">
    /// Current serialized state.
    /// </param>
    /// <param name="name">
    /// Exact member key from the current declaration.
    /// </param>
    /// <param name="type">
    /// Declared member type.
    /// </param>
    /// <param name="value">
    /// Replacement value, resolved in the owning scene.
    /// </param>
    /// <param name="serialization">
    /// Registry owning scene reference converters.
    /// </param>
    /// <param name="assets">
    /// Resolver for assets visible in the current scene.
    /// </param>
    /// <returns>
    /// Updated independent snapshots, including a newly declared member if absent.
    /// </returns>
    public byte[] ReplaceDetachedProperty(
        EngineObject owner,
        ReadOnlySpan<byte> state,
        string name,
        Type type,
        object? value,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        using IDisposable references = CreateReferences(ResolveScene(owner)).Enter();
        var members = new List<SerializationPropertySnapshot>(serialization.DecodePropertySnapshots(state));
        byte[] encoded = serialization.EncodeDetachedProperty(name, type, value, m_assetSerializationContext.Create(assets));
        SerializationPropertySnapshot replacement = serialization.DecodePropertySnapshots(encoded)[0];
        int index = members.FindIndex(member => member.name == name);
        if (index < 0)
        {
            members.Add(replacement);
        }
        else
        {
            members[index] = replacement;
        }
        return serialization.EncodePropertySnapshots(members);
    }

    /// <summary>
    /// Encodes a proposed property value in its scene owner's reference scope without changing that owner.
    /// </summary>
    /// <param name="owner">
    /// Live scene object whose scene defines allowed object references.
    /// </param>
    /// <param name="value">
    /// Borrowed value compatible with the declared property type.
    /// </param>
    /// <param name="valueType">
    /// Exact declared property type supplied by current serialization metadata.
    /// </param>
    /// <param name="serialization">
    /// Registry whose converter generation is pinned until encoding finishes.
    /// </param>
    /// <param name="assets">
    /// The owning asset resolver, also used by ordinary scene persistence.
    /// </param>
    /// <returns>
    /// Caller-owned neutral bytes. No object, type or converter lease is retained by the result.
    /// </returns>
    /// <remarks>
    /// Invoke on the scene owner thread. Stale, cross-scene and unsupported references fail through the ordinary scene converters.
    /// </remarks>
    public byte[] EncodeValue(
        EngineObject owner,
        object? value,
        Type valueType,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(valueType);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        using IDisposable references = CreateReferences(ResolveScene(owner)).Enter();
        using SerializationGeneration generation = serialization.CaptureGeneration();
        return generation.Encode(writer => writer.Write("value", value, valueType), m_assetSerializationContext.Create(assets));
    }

    /// <summary>
    /// Decodes a proposed property value in its current scene owner without assigning it to that owner.
    /// </summary>
    /// <param name="owner">
    /// Live scene object whose scene resolves referenced objects.
    /// </param>
    /// <param name="data">
    /// Value bytes produced by <see cref="EncodeValue"/>; ownership remains with the caller.
    /// </param>
    /// <param name="valueType">
    /// Exact current declared property type; encoded data cannot select an unrelated CLR type.
    /// </param>
    /// <param name="serialization">
    /// Registry whose converter generation is pinned until decoding finishes.
    /// </param>
    /// <param name="assets">
    /// Owning asset resolver used by scene persistence.
    /// </param>
    /// <returns>
    /// A decoded value that may borrow current scene or asset objects. Do not retain it beyond the owning generation.
    /// </returns>
    /// <remarks>
    /// Invoke on the owner thread. Invalid data or references throw before any property assignment; callers own application and rollback.
    /// </remarks>
    public object? DecodeValue(
        EngineObject owner,
        ReadOnlySpan<byte> data,
        Type valueType,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(valueType);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        using IDisposable references = CreateReferences(ResolveScene(owner)).Enter();
        using SerializationGeneration generation = serialization.CaptureGeneration();
        return generation.Decode(data, reader => reader.Read("value", valueType), m_assetSerializationContext.Create(assets));
    }

    /// <summary>
    /// Captures one persistent property without serializing the complete scene.
    /// </summary>
    /// <param name="target">
    /// The live scene object containing the property.
    /// </param>
    /// <param name="propertyName">
    /// The exact serialized member key.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The resolver used to preserve canonical asset references in captured values.
    /// </param>
    /// <returns>
    /// Neutral bytes that can be restored into the same logical object identity.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="target"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="propertyName"/> is empty or unknown.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the target is destroyed or not owned by a loaded scene.
    /// </exception>
    public byte[] CaptureProperty(
        EngineObject target,
        string propertyName,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        if (target is not ISerializable serializable)
        {
            throw new ArgumentException($"Scene object '{target.GetType().FullName}' is not serializable.", nameof(target));
        }
        ScenePropertyReferenceScope references = CreateReferences(ResolveScene(target));
        SerializationContext context = m_assetSerializationContext.Create(assets);
        using (references.Enter())
        {
            return serialization.CapturePropertyData(serializable, propertyName, context);
        }
    }

    /// <summary>
    /// Captures all persistent properties without serializing the complete scene.
    /// </summary>
    /// <param name="target">
    /// The live scene object whose state should be captured.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The resolver used to preserve canonical asset references in captured values, or null in a world without deployed assets.
    /// </param>
    /// <returns>
    /// Neutral bytes containing independently encoded properties.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="target"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the target is destroyed or not owned by a loaded scene.
    /// </exception>
    public byte[] CaptureProperties(
        EngineObject target,
        SerializationRegistry serialization,
        IAssetReferenceResolver? assets
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(serialization);
        if (target is not ISerializable serializable)
        {
            throw new ArgumentException($"Scene object '{target.GetType().FullName}' is not serializable.", nameof(target));
        }
        ScenePropertyReferenceScope references = CreateReferences(ResolveScene(target));
        SerializationContext context = assets is null ? SerializationContext.empty : m_assetSerializationContext.Create(assets);
        using (references.Enter())
        {
            return serialization.CapturePropertiesData(serializable, context);
        }
    }

    /// <summary>
    /// Captures each persistent property independently while preserving scene-reference identities.
    /// </summary>
    /// <param name="target">
    /// Live scene object whose properties should be captured.
    /// </param>
    /// <param name="serialization">
    /// Registry owning the active converter generation.
    /// </param>
    /// <param name="assets">
    /// Resolver used to preserve canonical asset references.
    /// </param>
    /// <returns>
    /// Stable ordered property snapshots suitable for compact delta comparison.
    /// </returns>
    public IReadOnlyList<SerializationPropertySnapshot> CapturePropertySnapshots(
        EngineObject target,
        SerializationRegistry serialization,
        IAssetReferenceResolver assets
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(assets);
        if (target is not ISerializable serializable)
        {
            throw new ArgumentException($"Scene object '{target.GetType().FullName}' is not serializable.", nameof(target));
        }
        ScenePropertyReferenceScope references = CreateReferences(ResolveScene(target));
        SerializationContext context = m_assetSerializationContext.Create(assets);
        using (references.Enter())
        {
            return serialization.CaptureProperties(serializable, context);
        }
    }

    /// <summary>
    /// Restores independently captured properties into a live scene object.
    /// </summary>
    /// <param name="target">
    /// The current object generation receiving the values.
    /// </param>
    /// <param name="data">
    /// Bytes produced by <see cref="CaptureProperty"/> or <see cref="CaptureProperties"/>.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry that owns the active converter generation.
    /// </param>
    /// <param name="assets">
    /// The resolver used to materialize canonical asset references in restored values, or null in a world without deployed assets.
    /// </param>
    /// <param name="mode">
    /// The policy applied to unavailable or mismatched current properties.
    /// </param>
    /// <returns>
    /// A summary of restored, ignored, and incompatible properties.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="target"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when strict restoration fails or the target is not in a loaded scene.
    /// </exception>
    public SerializationPropertyRestoreResult RestoreProperties(
        EngineObject target,
        ReadOnlySpan<byte> data,
        SerializationRegistry serialization,
        IAssetReferenceResolver? assets,
        SerializationPropertyRestoreMode mode = SerializationPropertyRestoreMode.Strict
    ) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(serialization);
        if (target is not ISerializable serializable)
        {
            throw new ArgumentException($"Scene object '{target.GetType().FullName}' is not serializable.", nameof(target));
        }
        ScenePropertyReferenceScope references = CreateReferences(ResolveScene(target));
        SerializationContext context = assets is null ? SerializationContext.empty : m_assetSerializationContext.Create(assets);
        using (references.Enter())
        {
            return serialization.RestorePropertiesData(serializable, data, mode, context);
        }
    }

    internal static ScenePropertyReferenceScope CreateReferences(
        GameScene scene,
        IReadOnlyDictionary<Guid, Guid>? aliases = null
    ) => new(scene, aliases);

    internal static GameScene ResolveScene(EngineObject target)
    {
        if (target.isDestroyed)
        {
            throw new InvalidOperationException($"Destroyed scene object '{target.identity.persistentID}' cannot be serialized.");
        }
        return target switch
        {
            GameScene scene when scene.isLoaded => scene,
            GameObject gameObject when gameObject.isRuntimeValid => gameObject.scene,
            GameBehavior component when !component.isDestroyed => component.gameObject.scene,
            GameSystem system when system.ownerScene is { isLoaded: true } owner => owner,
            _ => throw new InvalidOperationException(
                $"Scene object '{target.identity.persistentID}' is not owned by a loaded scene."
            )
        };
    }
}
