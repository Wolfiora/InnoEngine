using System;
using System.Linq;
using Inno.Animation;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Runtime;

/// <summary>
/// Identifies a writable serialized member on an animation player's component.
/// </summary>
/// <param name="componentTypeID">
/// Persistent identity of the exact component declaration.
/// </param>
/// <param name="member">
/// The persistent serialization member key.
/// </param>
/// <param name="channel">
/// An optional channel identity supplied by the property's declared type.
/// </param>
public readonly record struct AnimationPropertyBinding(
    Guid componentTypeID,
    string member,
    string? channel = null
) {
    internal const string PREFIX = "inno.property/";
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    /// <summary>
    /// Gets the stable identifier stored in an extension track.
    /// </summary>
    public string id
        => $"{PREFIX}{componentTypeID:N}/{Uri.EscapeDataString(member)}"
           + (channel is null ? string.Empty : $"/{Uri.EscapeDataString(channel)}");

    /// <summary>
    /// Captures an authored property value with its direct asset dependencies.
    /// </summary>
    /// <param name="serialization">
    /// The current serialization owner.
    /// </param>
    /// <param name="references">
    /// References available to the authored animation.
    /// </param>
    /// <param name="valueType">
    /// The exact declared property type.
    /// </param>
    /// <param name="value">
    /// The borrowed property value to detach.
    /// </param>
    /// <returns>
    /// A key payload owned by the animation document.
    /// </returns>
    public AnimationExtensionValue Capture(
        SerializationRegistry serialization,
        IAssetReferenceResolver? references,
        Type valueType,
        object? value
    ) {
        var emptyContext = new SerializationContext();
        var dependencies = new AssetDependencyCollection();
        SerializationContext context = references is null
                                       ? emptyContext.With(dependencies)
                                       : m_assetSerializationContext.Create(references, dependencies);
        return new AnimationExtensionValue
        {
            stableTypeID = componentTypeID,
            data = serialization.Encode(writer => writer.Write("value", value, valueType), context),
            dependencies = dependencies.dependencies.ToArray()
        };
    }

    /// <summary>
    /// Restores a captured key using the property's declared value type.
    /// </summary>
    /// <param name="serialization">
    /// The current serialization owner.
    /// </param>
    /// <param name="references">
    /// The owning asset reference resolver when available.
    /// </param>
    /// <param name="valueType">
    /// The declared key value type.
    /// </param>
    /// <param name="key">
    /// The detached key payload.
    /// </param>
    /// <returns>
    /// The decoded property or channel value.
    /// </returns>
    public object? Restore(
        SerializationRegistry serialization,
        IAssetReferenceResolver? references,
        Type valueType,
        AnimationExtensionValue key
    ) {
        var assetSerializationContext = new AssetSerializationContext();
        SerializationContext context = references is null ? new SerializationContext() : assetSerializationContext.Create(references);
        return serialization.Decode(key.data, reader => reader.Read("value", valueType), context);
    }
}
