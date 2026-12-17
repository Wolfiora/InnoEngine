using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("9f32552f-bad1-4e46-be3e-aa47a13afabb")]
internal sealed class Vector3PropertyChannels : AnimationPropertyChannels
{
    private static readonly IReadOnlyDictionary<string, AnimationPropertyChannel> AXES = CreateChannels(
        (
            owner,
            member
        ) => (Vector3)member.GetValue(owner)!,
        (
            owner,
            member,
            value
        ) => member.SetValue(owner, value)
    );

    /// <inheritdoc/>
    public override Type valueType => typeof(Vector3);

    /// <inheritdoc/>
    public override IReadOnlyDictionary<string, AnimationPropertyChannel> GetChannels(
        Type componentType,
        SerializationMemberMetadata property
    ) => AXES;

    internal static IReadOnlyDictionary<string, AnimationPropertyChannel> CreateChannels(
        Func<object, SerializationMemberMetadata, Vector3> read,
        Action<object, SerializationMemberMetadata, Vector3> write
    ) => new Dictionary<string, AnimationPropertyChannel>(StringComparer.Ordinal)
    {
        ["x"] = Axis("X", read, write, value => value.x, (
            value,
            x
        ) => new Vector3(x, value.y, value.z)),
        ["y"] = Axis("Y", read, write, value => value.y, (
            value,
            y
        ) => new Vector3(value.x, y, value.z)),
        ["z"] = Axis("Z", read, write, value => value.z, (
            value,
            z
        ) => new Vector3(value.x, value.y, z))
    }.AsReadOnly();

    private static AnimationPropertyChannel Axis(
        string label,
        Func<object, SerializationMemberMetadata, Vector3> read,
        Action<object, SerializationMemberMetadata, Vector3> write,
        Func<Vector3, float> select,
        Func<Vector3, float, Vector3> replace
    ) => new(
        typeof(float),
        label,
        (
            owner,
            member
        ) => select(read(owner, member)),
        (
            owner,
            member,
            axis
        ) => write(owner, member, replace(read(owner, member), (float)axis!))
    );
}
