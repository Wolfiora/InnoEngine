using Inno.Core.Serialization;
using Inno.Core.Serialization.Converters;
using Inno.Extensibility.Types;

namespace Inno.Animation;

[StableTypeID("1e38aaeb-b956-4399-92d1-e88889228f14")]
internal sealed class AnimationKeyframeConverter : SerializationConverter<AnimationKeyframe>
{
    /// <inheritdoc/>
    public override void Write(
        SerializationWriter writer,
        AnimationKeyframe value
    ) {
        writer.Write(nameof(AnimationKeyframe.time), value.time);
        writer.Write(nameof(AnimationKeyframe.value), value.value);
        if (value.outgoingInterpolation is { } interpolation)
        {
            writer.Write<AnimationInterpolation?>(nameof(AnimationKeyframe.outgoingInterpolation), interpolation);
        }
    }

    /// <inheritdoc/>
    public override AnimationKeyframe Read(SerializationReader reader)
    {
        _ = reader.TryRead(nameof(AnimationKeyframe.outgoingInterpolation), out AnimationInterpolation? interpolation);
        return new AnimationKeyframe
        {
            time = reader.Read<float>(nameof(AnimationKeyframe.time)),
            value = reader.Read<AnimationValue>(nameof(AnimationKeyframe.value)),
            outgoingInterpolation = interpolation
        };
    }
}
