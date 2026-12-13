using System;
using Inno.Core.Mathematics;

namespace Inno.Runtime;

/// <summary>
/// Provides Unity-style pseudo-random values from the stream of the runtime session bound to the current execution
/// context.
/// </summary>
/// <remarks>
/// Each session owns one deterministic stream seeded by <see cref="RuntimeSessionOptions.randomSeed"/>, so the same
/// seed and call order reproduce the same values on every platform. The stream belongs to the session's owner thread;
/// jobs and other threads must receive values from it instead of calling this façade. Live session handoff preserves its position.
/// </remarks>
public static class Random
{
    /// <summary>
    /// Gets the seed of the current session's stream.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static int seed => RuntimeSession.current.random.seed;

    /// <summary>
    /// Gets a uniformly distributed value in [0, 1).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static float value => RuntimeSession.current.random.NextSingle();

    /// <summary>
    /// Gets a uniformly distributed point inside or on the unit circle.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static Vector2 insideUnitCircle
    {
        get
        {
            RuntimeRandom random = RuntimeSession.current.random;
            while (true)
            {
                float x = random.NextSingle() * 2f - 1f;
                float y = random.NextSingle() * 2f - 1f;
                if (x * x + y * y <= 1f)
                {
                    return new Vector2(x, y);
                }
            }
        }
    }

    /// <summary>
    /// Gets a uniformly distributed point on the unit circle.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static Vector2 onUnitCircle
    {
        get
        {
            float angle = RuntimeSession.current.random.NextSingle() * MathF.Tau;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }
    }

    /// <summary>
    /// Returns a uniformly distributed integer.
    /// </summary>
    /// <param name="minInclusive">
    /// The inclusive lower bound.
    /// </param>
    /// <param name="maxExclusive">
    /// The exclusive upper bound; equal bounds return <paramref name="minInclusive"/>.
    /// </param>
    /// <returns>
    /// A value in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="maxExclusive"/> is less than <paramref name="minInclusive"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static int Range(
        int minInclusive,
        int maxExclusive
    ) => RuntimeSession.current.random.NextInt32(minInclusive, maxExclusive);

    /// <summary>
    /// Returns a uniformly distributed floating-point value.
    /// </summary>
    /// <param name="min">
    /// The inclusive lower bound.
    /// </param>
    /// <param name="max">
    /// The exclusive upper bound; equal bounds return <paramref name="min"/>.
    /// </param>
    /// <returns>
    /// A value in [<paramref name="min"/>, <paramref name="max"/>).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when a bound is not finite or <paramref name="max"/> is less than <paramref name="min"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no runtime session is bound to the current thread.
    /// </exception>
    public static float Range(
        float min,
        float max
    ) {
        if (!float.IsFinite(min) || !float.IsFinite(max) || max < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Random bounds must be finite and ordered.");
        }
        float value = min + RuntimeSession.current.random.NextSingle() * (max - min);
        return value < max ? value : min;
    }
}
