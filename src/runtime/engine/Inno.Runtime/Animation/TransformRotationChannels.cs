using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene.Components;

namespace Inno.Runtime;

[StableTypeID("89fa21b9-3c11-457a-a04b-3d5bc53f43c3")]
internal sealed class TransformRotationChannels : AnimationPropertyChannels
{
    private readonly IReadOnlyDictionary<string, AnimationPropertyChannel> m_axes = new Vector3ChannelFactory().Create(
        (
            owner,
            _
        ) => ((Transform)owner).localEulerAnglesXYZDegrees,
        (
            owner,
            _,
            value
        ) => ((Transform)owner).localEulerAnglesXYZDegrees = value
    );

    /// <inheritdoc/>
    public override Type valueType => typeof(Quaternion);

    /// <inheritdoc/>
    public override IReadOnlyDictionary<string, AnimationPropertyChannel> GetChannels(
        Type componentType,
        SerializationMemberMetadata property
    ) => componentType == typeof(Transform) && property.name == nameof(Transform.localRotation)
         ? m_axes
         : ReadOnlyDictionary<string, AnimationPropertyChannel>.Empty;
}
