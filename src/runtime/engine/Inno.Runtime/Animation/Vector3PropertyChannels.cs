using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("9f32552f-bad1-4e46-be3e-aa47a13afabb")]
internal sealed class Vector3PropertyChannels : AnimationPropertyChannels
{
    private readonly IReadOnlyDictionary<string, AnimationPropertyChannel> m_axes = new Vector3ChannelFactory().Create(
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
    ) => m_axes;
}
