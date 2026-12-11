using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("9f32552f-bad1-4e46-be3e-aa47a13afabb")]
internal sealed class Vector3PropertyChannels : AnimationPropertyChannels
{
    /// <inheritdoc/>
    public override Type valueType => typeof(Vector3);

    /// <inheritdoc/>
    public override IReadOnlyDictionary<string, AnimationPropertyChannel> channels { get; } = CreateChannels();

    private static Dictionary<string, AnimationPropertyChannel> CreateChannels()
        => new(StringComparer.Ordinal)
    {
        ["x"] = Axis("X", value => value.x, (
            value,
            x
        ) => new Vector3(x, value.y, value.z)),
        ["y"] = Axis("Y", value => value.y, (
            value,
            y
        ) => new Vector3(value.x, y, value.z)),
        ["z"] = Axis("Z", value => value.z, (
            value,
            z
        ) => new Vector3(value.x, value.y, z))
    };

    private static AnimationPropertyChannel Axis(
        string label,
        Func<Vector3, float> read,
        Func<Vector3, float, Vector3> replace
    ) => new(typeof(float), label, value => read((Vector3)value!), (
        value,
        axis
    ) => replace((Vector3)value!, (float)axis!));
}
