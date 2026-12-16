using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Serialization;

namespace Inno.Scene;

internal sealed class SerializedPropertyValueCodec
{
    internal byte[] Encode(
        SerializationMemberMetadata member,
        GameBehavior component,
        SerializationContext context,
        SceneReferenceScope references
    ) {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(references);
        object? value = member.GetValue(component);
        SerializationRegistry serialization = context.GetRequired<SerializationRegistry>();
        using (references.Enter())
        {
            return serialization.Encode(writer => writer.Write("value", value, member.type), context);
        }
    }

    internal void Decode(
        SerializationMemberMetadata member,
        GameBehavior component,
        ReadOnlySpan<byte> bytes,
        SerializationContext context,
        SceneReferenceScope references
    ) {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(references);
        SerializationRegistry serialization = context.GetRequired<SerializationRegistry>();
        using (references.Enter())
        {
            object? value = serialization.Decode(bytes, reader => reader.Read("value", member.type), context);
            member.SetValue(component, value);
        }
    }

    internal static IReadOnlyList<SerializationMemberMetadata> GetMembers(
        Type componentType,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(componentType);
        ArgumentNullException.ThrowIfNull(context);
        // A missing behavior keeps its original properties in opaque serialized bytes.
        if (componentType == typeof(MissingGameBehavior))
        {
            return [];
        }
        const PropertyVisibility PERSISTENT = PropertyVisibility.Serialize | PropertyVisibility.Deserialize;
        return context.GetRequired<SerializationRegistry>()
            .GetMetadata(componentType).members
            .Where(static member => (member.visibility & PERSISTENT) == PERSISTENT)
            .ToArray();
    }
}
