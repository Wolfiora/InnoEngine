using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Maps normalized segment time to interpolation progress using two cubic Bézier control points.
/// The endpoints are (0, 0) and (1, 1).
/// </summary>
public record struct AnimationBezierCurve
{
    /// <summary>
    /// Creates a straight transition where progress equals normalized time.
    /// </summary>
    public AnimationBezierCurve()
    {
        this.x1 = 0.25f;
        this.y1 = 0.25f;
        this.x2 = 0.75f;
        this.y2 = 0.75f;
    }

    /// <summary>
    /// Gets or sets the normalized time of the first control point.
    /// </summary>
    [SerializableProperty]
    public float x1 { get; set; }

    /// <summary>
    /// Gets or sets the normalized progress of the first control point.
    /// </summary>
    [SerializableProperty]
    public float y1 { get; set; }

    /// <summary>
    /// Gets or sets the normalized time of the second control point.
    /// </summary>
    [SerializableProperty]
    public float x2 { get; set; }

    /// <summary>
    /// Gets or sets the normalized progress of the second control point.
    /// </summary>
    [SerializableProperty]
    public float y2 { get; set; }

    /// <summary>
    /// Evaluates the interpolation progress at the supplied normalized time.
    /// </summary>
    /// <param name="time">
    /// The normalized time within the segment.
    /// </param>
    /// <returns>
    /// The interpolation weight between the two keyframe values.
    /// </returns>
    public readonly float Evaluate(float time)
    {
        if (time <= 0f || time >= 1f || x1 == y1 && x2 == y2)
        {
            return Math.Clamp(time, 0f, 1f);
        }
        float lower = 0f;
        float upper = 1f;
        for (int index = 0; index < 20; index++)
        {
            float parameter = (lower + upper) * 0.5f;
            if (Coordinate(parameter, x1, x2) < time)
            {
                lower = parameter;
            }
            else
            {
                upper = parameter;
            }
        }
        return Coordinate((lower + upper) * 0.5f, y1, y2);
    }

    internal readonly bool IsValid()
        => x1 is >= 0f and <= 1f && y1 is >= 0f and <= 1f
           && x2 is >= 0f and <= 1f && y2 is >= 0f and <= 1f;

    private readonly float Coordinate(
        float parameter,
        float first,
        float second
    ) {
        float rest = 1f - parameter;
        return 3f * rest * parameter * (rest * first + parameter * second)
               + parameter * parameter * parameter;
    }
}
