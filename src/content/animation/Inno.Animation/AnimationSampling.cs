namespace Inno.Animation;

/// <summary>
/// Provides backend-neutral interpolation and weighted composition used by animation runtimes.
/// </summary>
public static class AnimationSampling
{
    /// <summary>
    /// Samples a validated numeric track at a clip-local time.
    /// </summary>
    /// <param name="track">
    /// The track of ordered keyframes.
    /// </param>
    /// <param name="time">
    /// The sample time in seconds.
    /// </param>
    /// <returns>
    /// The keyframe value or interpolated value.
    /// </returns>
    public static AnimationValue SampleTrack(
        AnimationTrack track,
        float time
    ) {
        AnimationKeyframe[] keys = track.keyframes;
        if (time <= keys[0].time)
        {
            return keys[0].value;
        }
        for (int index = 1; index < keys.Length; index++)
        {
            if (time > keys[index].time)
            {
                continue;
            }
            AnimationKeyframe left = keys[index - 1];
            AnimationKeyframe right = keys[index];
            if (time == right.time)
            {
                return right.value;
            }
            AnimationInterpolation rule = left.outgoingInterpolation ?? track.interpolation;
            if (rule == AnimationInterpolation.Step || right.time <= left.time)
            {
                return left.value;
            }
            float t = (time - left.time) / (right.time - left.time);
            float amount = rule switch
            {
                AnimationInterpolation.EaseIn => t * t,
                AnimationInterpolation.EaseOut => t * (2f - t),
                AnimationInterpolation.SmoothStep => t * t * (3f - 2f * t),
                AnimationInterpolation.CubicBezier => left.outgoingCurve!.Value.Evaluate(t),
                _ => t
            };
            return Interpolate(left.value, right.value, amount);
        }
        return keys[^1].value;
    }

    /// <summary>
    /// Interpolates compatible values, normalizing quaternion output.
    /// </summary>
    /// <param name="left">
    /// The initial value.
    /// </param>
    /// <param name="right">
    /// The final value of the same kind.
    /// </param>
    /// <param name="amount">
    /// The interpolation fraction, clamped to zero through one.
    /// </param>
    /// <returns>
    /// The interpolated value.
    /// </returns>
    public static AnimationValue Interpolate(
        AnimationValue left,
        AnimationValue right,
        float amount
    ) => AnimationValue.Lerp(left, right, amount);

    /// <summary>
    /// Adds one weighted value to an accumulation of the same kind.
    /// </summary>
    /// <param name="sum">
    /// The current weighted sum.
    /// </param>
    /// <param name="value">
    /// The value to accumulate.
    /// </param>
    /// <param name="weight">
    /// The blend weight.
    /// </param>
    /// <returns>
    /// The updated sum.
    /// </returns>
    public static AnimationValue AddWeighted(
        AnimationValue sum,
        AnimationValue value,
        float weight
    ) => AnimationValue.AddWeighted(sum, value, weight);

    /// <summary>
    /// Normalizes a weighted sum, including quaternion normalization.
    /// </summary>
    /// <param name="sum">
    /// The accumulated sum.
    /// </param>
    /// <param name="inverseWeight">
    /// The reciprocal total weight.
    /// </param>
    /// <returns>
    /// The final blended value.
    /// </returns>
    public static AnimationValue CompleteWeighted(
        AnimationValue sum,
        float inverseWeight
    ) => AnimationValue.WeightedAverage(sum, inverseWeight);
}
