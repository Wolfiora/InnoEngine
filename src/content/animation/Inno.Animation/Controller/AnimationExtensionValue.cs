using System;
using System.Linq;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Stores a detached extension value and its direct asset dependencies.
/// </summary>
public sealed class AnimationExtensionValue : ISerializable
{
    /// <summary>
    /// Creates an empty value for deserialization.
    /// </summary>
    public AnimationExtensionValue() {}

    /// <summary>
    /// Copies a value captured through the asset system's property serializer.
    /// </summary>
    /// <param name="snapshot">
    /// The neutral property bytes and dependencies from the same capture.
    /// </param>
    public AnimationExtensionValue(AssetPropertySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        this.stableTypeID = snapshot.stableTypeID;
        this.data = snapshot.data.ToArray();
        this.dependencies = snapshot.dependencies.ToArray();
    }

    /// <summary>
    /// Gets or sets the stable type identity of the value's property schema.
    /// </summary>
    public Guid stableTypeID { get; set; }

    /// <summary>
    /// Gets or sets the serialized native properties of the value.
    /// </summary>
    public byte[] data { get; set; } = [];

    /// <summary>
    /// Gets or sets the dependencies captured with the properties.
    /// </summary>
    public AssetDependency[] dependencies { get; set; } = [];

    /// <summary>
    /// Restores the provider's typed value through the owning animation's asset context.
    /// </summary>
    /// <typeparam name="TValue">
    /// The provider's registered serializable value type.
    /// </typeparam>
    /// <param name="owner">
    /// The loaded animation that owns the payload.
    /// </param>
    /// <param name="target">
    /// The detached value that will receive the serialized properties.
    /// </param>
    public void Restore<TValue>(
        AnimationAsset owner,
        TValue target
    ) where TValue : class, ISerializable
        => owner.RestoreProperties(stableTypeID, data, target);
}
