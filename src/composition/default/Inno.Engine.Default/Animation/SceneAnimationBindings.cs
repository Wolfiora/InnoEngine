using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Inno.Animation;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Engine.Default;

internal sealed class SceneAnimationBindings(
    IdentityDomainID domainID,
    TypeCatalog types,
    SerializationRegistry serialization,
    IAssetReferenceResolver? assets
) {
    private readonly ConditionalWeakTable<TypeCacheSnapshot, Dictionary<AnimationBindingID, ResolvedBinding?>> m_schemas = new();

    internal bool TryApply(AnimationSample sample)
    {
        if (sample.target.Resolve<GameObject>() is not { isRuntimeValid: true } owner
            || owner.identity.runtimeIdentity?.domainID != domainID
        ) {
            return false;
        }
        Dictionary<AnimationBindingID, ResolvedBinding?> schemas = m_schemas.GetValue(types.current, static _ => []);
        if (!schemas.TryGetValue(sample.binding, out ResolvedBinding? resolved))
        {
            resolved = Resolve(sample.binding);
            if (resolved is not null)
            {
                schemas.Add(sample.binding, resolved);
            }
        }
        if (resolved is not { } binding)
        {
            return false;
        }
        if (!owner.activeInHierarchy)
        {
            return true;
        }

        foreach (GameComponent component in owner.GetComponents())
        {
            if (!component.isDestroyed && component.GetType() == binding.componentType)
            {
                return TryWrite(binding, component, sample);
            }
        }
        return false;
    }

    private ResolvedBinding? Resolve(AnimationBindingID id)
        => AnimationPropertyBinding.TryParse(id.value, out AnimationPropertyBinding binding)
           && binding.Resolve(types, serialization) is { } property
           ? new ResolvedBinding(binding, property.component, property.member, property.channel)
           : null;

    private bool TryWrite(
        ResolvedBinding binding,
        GameComponent component,
        AnimationSample sample
    ) {
        Type valueType = binding.channel?.valueType ?? binding.member.type;
        object? value;
        if (sample.extension is { } segment)
        {
            if (!binding.key.TryEvaluate(types, serialization, assets, valueType, segment, out value))
            {
                return false;
            }
        }
        else
        {
            if (sample.value.kind != AnimationPropertyBinding.GetNumericKind(valueType))
            {
                return false;
            }
            value = ConvertValue(sample.value, valueType);
        }
        if (binding.channel is { } channel)
        {
            channel.write(component, binding.member, value);
        }
        else
        {
            binding.member.SetValue(component, value);
        }
        return true;
    }

    private static object? ConvertValue(
        AnimationValue value,
        Type valueType
    ) => value.kind switch
    {
        AnimationValueKind.Scalar when valueType == typeof(double) => (double)value.x,
        AnimationValueKind.Scalar => value.x,
        AnimationValueKind.Vector2 => new Vector2(value.x, value.y),
        AnimationValueKind.Vector3 => new Vector3(value.x, value.y, value.z),
        AnimationValueKind.Vector4 => new Vector4(value.x, value.y, value.z, value.w),
        AnimationValueKind.Quaternion => new Quaternion(value.x, value.y, value.z, value.w),
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    private readonly record struct ResolvedBinding(
        AnimationPropertyBinding key,
        Type componentType,
        SerializationMemberMetadata member,
        AnimationPropertyChannel? channel
    );
}
