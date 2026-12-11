namespace Inno.Animation;

/// <summary>
/// Selects how values are sampled between adjacent keyframes.
/// </summary>
public enum AnimationInterpolation
{
    /// <summary>
    /// Holds the previous keyframe value until the next keyframe.
    /// </summary>
    Step,
    /// <summary>
    /// Blends linearly between adjacent keyframes.
    /// </summary>
    Linear,
    /// <summary>
    /// Starts slowly and accelerates through the interval.
    /// </summary>
    EaseIn,
    /// <summary>
    /// Starts quickly and decelerates through the interval.
    /// </summary>
    EaseOut,
    /// <summary>
    /// Smoothly accelerates and decelerates, with zero slope at both endpoints.
    /// </summary>
    SmoothStep,
    /// <summary>
    /// Evaluates the outgoing keyframe's cubic Bézier curve.
    /// </summary>
    CubicBezier
}
