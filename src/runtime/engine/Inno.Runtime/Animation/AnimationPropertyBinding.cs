using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Inno.Animation;
using Inno.Assets;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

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
    private const string PREFIX = "inno.property/";

    private static readonly ConditionalWeakTable<TypeCacheSnapshot, Dictionary<Type, Dictionary<string, AnimationPropertyTransition>>>
        TRANSITIONS = new();

    private static readonly ConditionalWeakTable<TypeCacheSnapshot, Dictionary<Type, List<AnimationPropertyChannels>>> CHANNELS = new();

    /// <summary>
    /// Gets the stable identifier stored in an extension track.
    /// </summary>
    public string id
        => $"{PREFIX}{componentTypeID:N}/{Uri.EscapeDataString(member)}"
           + (channel is null ? string.Empty : $"/{Uri.EscapeDataString(channel)}");

    /// <summary>
    /// Resolves the component's current declaration and member metadata.
    /// </summary>
    /// <param name="types">
    /// The current component type catalog.
    /// </param>
    /// <param name="serialization">
    /// The serialization owner for the same generation.
    /// </param>
    /// <returns>
    /// The component type, member and optional channel when available.
    /// </returns>
    public (Type component, SerializationMemberMetadata member, AnimationPropertyChannel? channel)? Resolve(
        TypeCatalog types,
        SerializationRegistry serialization
    ) {
        if (!types.TryResolve(new TypeRef(componentTypeID), out Type? component)
            || !typeof(GameComponent).IsAssignableFrom(component)
        ) {
            return null;
        }
        string name = member;
        SerializationMemberMetadata? property = serialization.GetMetadata(component!).members.FirstOrDefault(
            candidate => candidate.name == name && IsEligible(candidate)
        );
        if (property is null)
        {
            return null;
        }
        AnimationPropertyChannel? accessor = null;
        if (channel != null && !GetChannels(types, component!, property).TryGetValue(channel, out accessor))
        {
            return null;
        }
        return (component!, property, accessor);
    }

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
        var dependencies = new AssetDependencyCollection();
        SerializationContext context = references is null
                                       ? SerializationContext.empty.With(dependencies)
                                       : AssetSerializationContext.Create(references, dependencies);
        return new AnimationExtensionValue
        {
            stableTypeID = componentTypeID,
            data = serialization.Encode(writer => writer.Write("value", value, valueType), context),
            dependencies = dependencies.dependencies.ToArray()
        };
    }

    /// <summary>
    /// Decodes a captured property segment with its authored interpolation policy.
    /// </summary>
    /// <param name="types">
    /// The active generation that supplies transition providers.
    /// </param>
    /// <param name="serialization">
    /// The serialization owner for this generation.
    /// </param>
    /// <param name="assets">
    /// The reference resolver belonging to the receiving world, if any.
    /// </param>
    /// <param name="valueType">
    /// The exact declared property or channel value type previously resolved for this binding.
    /// </param>
    /// <param name="segment">
    /// The borrowed key interval to evaluate.
    /// </param>
    /// <param name="value">
    /// Receives the decoded property value.
    /// </param>
    /// <returns>
    /// True when the interval has a value for this serialized property schema.
    /// </returns>
    public bool TryEvaluate(
        TypeCatalog types,
        SerializationRegistry serialization,
        IAssetReferenceResolver? assets,
        Type valueType,
        AnimationExtensionSegment segment,
        out object? value
    ) {
        value = null;
        if (segment.left?.value is not { } left || left.stableTypeID != componentTypeID)
        {
            return false;
        }
        value = Restore(serialization, assets, valueType, left);
        if (segment.transitionID is { } id && segment.right?.value is { } right && right.stableTypeID == componentTypeID
            && FindTransitions(types, valueType)?.TryGetValue(id, out AnimationPropertyTransition? transition) == true
        ) {
            value = transition.Evaluate(value, Restore(serialization, assets, valueType, right), segment.transitionProgress);
        }
        return true;
    }

    /// <summary>
    /// Parses an extension binding identifier for a serialized member.
    /// </summary>
    /// <param name="id">
    /// The candidate binding identifier.
    /// </param>
    /// <param name="binding">
    /// Receives the parsed property binding when present.
    /// </param>
    /// <returns>
    /// Whether the identifier describes a property binding.
    /// </returns>
    public static bool TryParse(
        string id,
        out AnimationPropertyBinding binding
    ) {
        binding = default;
        int separator = PREFIX.Length + 32;
        if (id.Length <= separator + 1 || !id.StartsWith(PREFIX, StringComparison.Ordinal) || id[separator] != '/'
            || !Guid.TryParseExact(id.AsSpan(PREFIX.Length, 32), "N", out Guid typeID) || typeID == Guid.Empty
        ) {
            return false;
        }
        string path = id[(separator + 1)..];
        int channelSeparator = path.IndexOf('/');
        if (channelSeparator == 0 || channelSeparator == path.Length - 1)
        {
            return false;
        }
        binding = channelSeparator < 0
                  ? new AnimationPropertyBinding(typeID, Uri.UnescapeDataString(path))
                  : new AnimationPropertyBinding(
                      typeID,
                      Uri.UnescapeDataString(path[..channelSeparator]),
                      Uri.UnescapeDataString(path[(channelSeparator + 1)..])
                  );
        return true;
    }

    /// <summary>
    /// Checks whether a member can be read and assigned as an animation property.
    /// </summary>
    /// <param name="metadata">
    /// The member's generated serialization metadata.
    /// </param>
    /// <returns>
    /// Whether the member supports persistence and readable and writable runtime access.
    /// </returns>
    public static bool IsEligible(SerializationMemberMetadata metadata)
        => (metadata.visibility & PropertyVisibility.Show) == PropertyVisibility.Show;

    /// <summary>
    /// Gets the numeric sample kind assignable to a Scene property or channel.
    /// </summary>
    /// <param name="valueType">
    /// The declared value type.
    /// </param>
    /// <returns>
    /// The supported numeric kind, or null for properties that require an extension payload.
    /// </returns>
    public static AnimationValueKind? GetNumericKind(Type valueType)
        => valueType == typeof(float) || valueType == typeof(double)
           ? AnimationValueKind.Scalar
           : valueType == typeof(Vector2)
             ? AnimationValueKind.Vector2
             : valueType == typeof(Vector3)
               ? AnimationValueKind.Vector3
               : valueType == typeof(Vector4)
                 ? AnimationValueKind.Vector4
                 : valueType == typeof(Quaternion)
                   ? AnimationValueKind.Quaternion
                   : null;

    /// <summary>
    /// Lists animatable channels supplied by the current generation for a property declaration.
    /// </summary>
    /// <param name="types">
    /// The type catalog used for provider discovery.
    /// </param>
    /// <param name="componentType">
    /// The concrete component type exposing the property.
    /// </param>
    /// <param name="property">
    /// The eligible serialized property.
    /// </param>
    /// <returns>
    /// The channels supplied by providers for the declared type.
    /// </returns>
    public static IReadOnlyDictionary<string, AnimationPropertyChannel> GetChannels(
        TypeCatalog types,
        Type componentType,
        SerializationMemberMetadata property
    ) {
        List<AnimationPropertyChannels>? providers = CHANNELS.GetValue(types.current, DiscoverChannels).GetValueOrDefault(property.type);
        if (providers is null)
        {
            return ReadOnlyDictionary<string, AnimationPropertyChannel>.Empty;
        }
        if (providers.Count == 1)
        {
            return providers[0].GetChannels(componentType, property);
        }

        var channels = new Dictionary<string, AnimationPropertyChannel>(StringComparer.Ordinal);
        foreach (AnimationPropertyChannels provider in providers)
        {
            foreach ((string key, AnimationPropertyChannel channel) in provider.GetChannels(componentType, property))
            {
                if (!channels.TryAdd(key, channel))
                {
                    throw new InvalidOperationException(
                        $"Multiple channel providers supply '{key}' for {componentType.Name}.{property.name}."
                    );
                }
            }
        }
        return channels;
    }

    /// <summary>
    /// Lists the curve transitions supplied by the current generation for a property declaration.
    /// </summary>
    /// <param name="types">
    /// The type catalog used for provider discovery.
    /// </param>
    /// <param name="valueType">
    /// The exact declared property type.
    /// </param>
    /// <returns>
    /// Stable provider IDs paired with their transition labels.
    /// </returns>
    public static IReadOnlyDictionary<string, string> GetTransitionModes(
        TypeCatalog types,
        Type valueType
    ) => FindTransitions(types, valueType)?.ToDictionary(pair => pair.Key, pair => pair.Value.label) ?? [];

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
    public static object? Restore(
        SerializationRegistry serialization,
        IAssetReferenceResolver? references,
        Type valueType,
        AnimationExtensionValue key
    ) {
        SerializationContext context = references is null ? SerializationContext.empty : AssetSerializationContext.Create(references);
        return serialization.Decode(key.data, reader => reader.Read("value", valueType), context);
    }

    private static Dictionary<string, AnimationPropertyTransition>? FindTransitions(
        TypeCatalog types,
        Type valueType
    ) => TRANSITIONS.GetValue(types.current, Discover).GetValueOrDefault(valueType);

    private static Dictionary<Type, Dictionary<string, AnimationPropertyTransition>> Discover(TypeCacheSnapshot types)
    {
        var transitions = new Dictionary<Type, Dictionary<string, AnimationPropertyTransition>>();
        foreach (TypeRef reference in types.GetSubTypesOf<AnimationPropertyTransition>())
        {
            Type type = reference.Resolve(types);
            if (!type.IsAbstract && types.CanCreateInstance(reference)
                && types.CreateInstance(type) is AnimationPropertyTransition transition
            ) {
                if (!transitions.TryGetValue(transition.valueType, out Dictionary<string, AnimationPropertyTransition>? modes))
                {
                    modes = new Dictionary<string, AnimationPropertyTransition>(StringComparer.Ordinal);
                    transitions.Add(transition.valueType, modes);
                }
                modes.Add(reference.stableID.ToString("N"), transition);
            }
        }
        return transitions;
    }

    private static Dictionary<Type, List<AnimationPropertyChannels>> DiscoverChannels(TypeCacheSnapshot types)
    {
        var channels = new Dictionary<Type, List<AnimationPropertyChannels>>();
        foreach (TypeRef reference in types.GetSubTypesOf<AnimationPropertyChannels>())
        {
            Type type = reference.Resolve(types);
            if (!type.IsAbstract && types.CanCreateInstance(reference)
                && types.CreateInstance(type) is AnimationPropertyChannels provider
            ) {
                if (!channels.TryGetValue(provider.valueType, out List<AnimationPropertyChannels>? providers))
                {
                    providers = [];
                    channels.Add(provider.valueType, providers);
                }
                providers.Add(provider);
            }
        }
        return channels;
    }
}
