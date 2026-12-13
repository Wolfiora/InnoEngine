using System;

namespace Inno.Core.Mathematics;

/// <summary>
/// Produces a deterministic pseudorandom sequence from an explicit seed.
/// </summary>
/// <remarks>
/// Each instance has independent mutable state and must not be shared across concurrent callers.
/// This generator is not suitable for cryptography.
/// </remarks>
public sealed class RandomStream
{
    private uint m_s0;
    private uint m_s1;
    private uint m_s2;
    private uint m_s3;

    /// <summary>
    /// Initializes an independent stream.
    /// </summary>
    /// <param name="seed">
    /// Signed seed whose bits select the initial stream state.
    /// </param>
    public RandomStream(int seed)
    {
        ulong state = (uint)seed;
        ulong first = SplitMix64(ref state);
        ulong second = SplitMix64(ref state);
        m_s0 = (uint)first;
        m_s1 = (uint)(first >> 32);
        m_s2 = (uint)second;
        m_s3 = (uint)(second >> 32);
    }

    /// <summary>
    /// Reopens the exact position captured from a compatible stream.
    /// </summary>
    /// <param name="state">
    /// The original stream words packed in order.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Every state word is zero.
    /// </exception>
    public RandomStream((ulong low, ulong high) state)
    {
        if ((state.low | state.high) == 0)
        {
            throw new ArgumentException("A random stream cannot have an all-zero state.", nameof(state));
        }
        m_s0 = (uint)state.low;
        m_s1 = (uint)(state.low >> 32);
        m_s2 = (uint)state.high;
        m_s3 = (uint)(state.high >> 32);
    }

    /// <summary>
    /// Captures the stream position without consuming a sample.
    /// </summary>
    /// <returns>
    /// The stream words packed in order for restoration by the same implementation.
    /// </returns>
    public (ulong low, ulong high) CaptureState() => (((ulong)m_s1 << 32) | m_s0, ((ulong)m_s3 << 32) | m_s2);

    /// <summary>
    /// Advances the stream and returns a uniformly sampled value in [0, 1).
    /// </summary>
    /// <returns>
    /// The sampled value.
    /// </returns>
    public float NextSingle() => (NextUInt32() >> 8) * (1f / (1 << 24));

    /// <summary>
    /// Returns an unbiased sample from the specified integer interval.
    /// </summary>
    /// <param name="minInclusive">
    /// The inclusive lower bound.
    /// </param>
    /// <param name="maxExclusive">
    /// The exclusive upper bound, or the lower bound for an empty interval.
    /// </param>
    /// <returns>
    /// The sample, or the common bound without advancing the stream if both bounds are equal.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The upper bound is below the lower bound.
    /// </exception>
    public int NextInt32(
        int minInclusive,
        int maxExclusive
    ) {
        if (maxExclusive < minInclusive)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "The maximum cannot be less than the minimum.");
        }
        uint range = (uint)((long)maxExclusive - minInclusive);
        if (range == 0)
        {
            return minInclusive;
        }
        ulong product = (ulong)NextUInt32() * range;
        uint low = (uint)product;
        if (low < range)
        {
            uint threshold = (0u - range) % range;
            while (low < threshold)
            {
                product = (ulong)NextUInt32() * range;
                low = (uint)product;
            }
        }
        return (int)(minInclusive + (long)(product >> 32));
    }

    private uint NextUInt32()
    {
        uint result = uint.RotateLeft(m_s1 * 5, 7) * 9;
        uint shifted = m_s1 << 9;
        m_s2 ^= m_s0;
        m_s3 ^= m_s1;
        m_s1 ^= m_s2;
        m_s0 ^= m_s3;
        m_s2 ^= shifted;
        m_s3 = uint.RotateLeft(m_s3, 11);
        return result;
    }

    private static ulong SplitMix64(ref ulong state)
    {
        ulong value = state += 0x9E37_79B9_7F4A_7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D0_49BB_1331_11EBUL;
        return value ^ (value >> 31);
    }
}
