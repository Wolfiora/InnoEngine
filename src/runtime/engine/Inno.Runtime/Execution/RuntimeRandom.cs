using System;
using Inno.Core.Execution;

namespace Inno.Runtime;

internal sealed class RuntimeRandom
{
    private static readonly ExecutionSlot<RuntimeRandom> CURRENT_SCOPE = new("random");

    private uint m_s0;
    private uint m_s1;
    private uint m_s2;
    private uint m_s3;

    internal RuntimeRandom(int seed)
    {
        this.seed = seed;
        ulong state = (uint)seed;
        ulong first = SplitMix64(ref state);
        ulong second = SplitMix64(ref state);
        m_s0 = (uint)first;
        m_s1 = (uint)(first >> 32);
        m_s2 = (uint)second;
        m_s3 = (uint)(second >> 32);
    }

    internal static RuntimeRandom current => CURRENT_SCOPE.current;

    internal int seed { get; }

    internal IDisposable EnterScope() => CURRENT_SCOPE.Enter(this, threadAffine: true);

    internal float NextSingle() => (NextUInt32() >> 8) * (1f / (1 << 24));

    internal int NextInt32(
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
