using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;

namespace Inno.Runtime;

internal sealed class Vector3ChannelFactory
{
    internal IReadOnlyDictionary<string, AnimationPropertyChannel> Create(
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
    };

    private AnimationPropertyChannel Axis(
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
