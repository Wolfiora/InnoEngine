using System;
using Inno.Core.Mathematics;

namespace Inno.Runtime;

internal sealed class RuntimeRandom
{
    private RandomStream m_stream;

    internal RuntimeRandom(int seed)
    {
        this.seed = seed;
        m_stream = new RandomStream(seed);
    }

    internal int seed { get; private set; }

    internal (ulong low, ulong high) CaptureState() => m_stream.CaptureState();

    internal void RestoreState(
        int seed,
        RandomStream stream
    ) {
        this.seed = seed;
        m_stream = stream;
    }

    internal float NextSingle() => m_stream.NextSingle();

    internal int NextInt32(
        int minInclusive,
        int maxExclusive
    ) => m_stream.NextInt32(minInclusive, maxExclusive);
}
