using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Inno.Animation;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Runtime;

/// <summary>
/// Resolves animation property tracks against the current type and serialization generations.
/// </summary>
public sealed class AnimationPropertyCatalog
{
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
    public bool TryParse(
        string id,
        out AnimationPropertyBinding binding
    ) {
        binding = default;
        int separator = AnimationPropertyBinding.PREFIX.Length + 32;
        if (id.Length <= separator + 1 || !id.StartsWith(AnimationPropertyBinding.PREFIX, StringComparison.Ordinal) || id[separator] != '/'
            || !Guid.TryParseExact(id.AsSpan(AnimationPropertyBinding.PREFIX.Length, 32), "N", out Guid typeID) || typeID == Guid.Empty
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
    public bool IsEligible(SerializationMemberMetadata metadata)
        => (metadata.visibility & PropertyVisibility.Show) == PropertyVisibility.Show;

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
    public IReadOnlyDictionary<string, AnimationPropertyChannel> GetChannels(
        TypeCatalog types,
        Type componentType,
        SerializationMemberMetadata property
    ) {
        List<AnimationPropertyChannels>? providers = types.current
            .GetOrCreateProjection(static snapshot => new ChannelIndex(snapshot))
            .byValueType.GetValueOrDefault(property.type);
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
    public IReadOnlyDictionary<string, string> GetTransitionModes(
        TypeCatalog types,
        Type valueType
    ) => FindTransitions(types, valueType)?.ToDictionary(pair => pair.Key, pair => pair.Value.label) ?? [];

    /// <summary>
    /// Resolves the component's current declaration and member metadata.
    /// </summary>
    /// <param name="binding">
    /// The serialized member and optional channel to resolve.
    /// </param>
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
        AnimationPropertyBinding binding,
        TypeCatalog types,
        SerializationRegistry serialization
    ) {
        if (!types.TryResolve(new TypeRef(binding.componentTypeID), out Type? component)
            || !typeof(GameComponent).IsAssignableFrom(component)
        ) {
            return null;
        }
        string name = binding.member;
        SerializationMemberMetadata? property = serialization.GetMetadata(component!).members.FirstOrDefault(
            candidate => candidate.name == name && IsEligible(candidate)
        );
        if (property is null)
        {
            return null;
        }
        AnimationPropertyChannel? accessor = null;
        if (binding.channel is not null && !GetChannels(types, component!, property).TryGetValue(binding.channel, out accessor))
        {
            return null;
        }
        return (component!, property, accessor);
    }

    internal void Apply(
        GameObject owner,
        AnimationPropertyBinding binding,
        TypeCatalog types,
        SerializationRegistry serialization,
        IAssetReferenceResolver? assets,
        AnimationExtensionSegment segment
    ) {
        if (segment.left?.value is not { } left || left.stableTypeID != binding.componentTypeID
            || Resolve(binding, types, serialization) is not { } property
        ) {
            return;
        }
        GameComponent? target = owner.GetComponents().FirstOrDefault(item => item.GetType() == property.component);
        if (target is null)
        {
            return;
        }
        Type valueType = property.channel?.valueType ?? property.member.type;
        object? value = binding.Restore(serialization, assets, valueType, left);
        if (segment.transitionID is { } id && segment.right?.value is { } right && right.stableTypeID == binding.componentTypeID
            && FindTransitions(types, valueType)?.TryGetValue(id, out AnimationPropertyTransition? transition) == true
        ) {
            value = transition.Evaluate(value, binding.Restore(serialization, assets, valueType, right), segment.transitionProgress);
        }
        if (property.channel is { } channel)
        {
            channel.write(target, property.member, value);
        }
        else
        {
            property.member.SetValue(target, value);
        }
    }

    private Dictionary<string, AnimationPropertyTransition>? FindTransitions(
        TypeCatalog types,
        Type valueType
    ) => types.current
        .GetOrCreateProjection(static snapshot => new TransitionIndex(snapshot))
        .byValueType.GetValueOrDefault(valueType);

    private sealed class TransitionIndex
    {
        internal TransitionIndex(TypeCacheSnapshot types)
        {
            foreach (TypeRef reference in types.GetSubTypesOf<AnimationPropertyTransition>())
            {
                Type type = reference.Resolve(types);
                if (!type.IsAbstract && types.CanCreateInstance(reference)
                    && types.CreateInstance(type) is AnimationPropertyTransition transition
                ) {
                    if (!byValueType.TryGetValue(transition.valueType, out Dictionary<string, AnimationPropertyTransition>? modes))
                    {
                        modes = new Dictionary<string, AnimationPropertyTransition>(StringComparer.Ordinal);
                        byValueType.Add(transition.valueType, modes);
                    }
                    modes.Add(reference.stableID.ToString("N"), transition);
                }
            }
        }

        internal Dictionary<Type, Dictionary<string, AnimationPropertyTransition>> byValueType { get; } = [];
    }

    private sealed class ChannelIndex
    {
        internal ChannelIndex(TypeCacheSnapshot types)
        {
            foreach (TypeRef reference in types.GetSubTypesOf<AnimationPropertyChannels>())
            {
                Type type = reference.Resolve(types);
                if (!type.IsAbstract && types.CanCreateInstance(reference)
                    && types.CreateInstance(type) is AnimationPropertyChannels provider
                ) {
                    if (!byValueType.TryGetValue(provider.valueType, out List<AnimationPropertyChannels>? providers))
                    {
                        providers = [];
                        byValueType.Add(provider.valueType, providers);
                    }
                    providers.Add(provider);
                }
            }
        }

        internal Dictionary<Type, List<AnimationPropertyChannels>> byValueType { get; } = [];
    }
}
