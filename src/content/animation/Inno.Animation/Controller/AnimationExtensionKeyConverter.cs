using System;
using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Extensibility.Types;

namespace Inno.Animation;

[StableTypeID("85fbe35e-6b96-4b21-a6a6-0844bbe57e52")]
internal sealed class AnimationExtensionKeyConverter : SerializationConverter<AnimationExtensionKey>
{
    /// <inheritdoc/>
    public override void Write(
        SerializationWriter writer,
        AnimationExtensionKey value
    ) {
        writer.Write(nameof(AnimationExtensionKey.id), value.id);
        writer.Write(nameof(AnimationExtensionKey.frame), value.frame);
        writer.Write(nameof(AnimationExtensionKey.value), value.value);
        if (value.outgoingTransitionID is { } transition)
        {
            writer.Write(nameof(AnimationExtensionKey.outgoingTransitionID), transition);
        }
    }

    /// <inheritdoc/>
    public override AnimationExtensionKey Read(SerializationReader reader)
    {
        _ = reader.TryRead(nameof(AnimationExtensionKey.outgoingTransitionID), out string? transition);
        return new AnimationExtensionKey
        {
            id = reader.Read<Guid>(nameof(AnimationExtensionKey.id)),
            frame = reader.Read<int>(nameof(AnimationExtensionKey.frame)),
            value = reader.Read<AnimationExtensionValue?>(nameof(AnimationExtensionKey.value)),
            outgoingTransitionID = transition
        };
    }
}
