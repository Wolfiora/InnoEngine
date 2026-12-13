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

    internal Vector2 insideUnitCircle
    {
        get
        {
            while (true)
            {
                float x = NextSingle() * 2f - 1f;
                float y = NextSingle() * 2f - 1f;
                if (x * x + y * y <= 1f)
                {
                    return new Vector2(x, y);
                }
            }
        }
    }

    internal Vector2 onUnitCircle
    {
        get
        {
            float angle = NextSingle() * MathF.Tau;
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }
    }

    internal float NextSingle() => m_stream.NextSingle();

    internal float NextSingle(
        float min,
        float max
    ) {
        if (!float.IsFinite(min) || !float.IsFinite(max) || max < min)
        {
            throw new ArgumentOutOfRangeException(nameof(max), "Random bounds must be finite and ordered.");
        }
        float value = min + NextSingle() * (max - min);
        return value < max ? value : min;
    }

    internal (ulong low, ulong high) CaptureState() => m_stream.CaptureState();

    internal void RestoreState(
        int seed,
        RandomStream stream
    ) {
        this.seed = seed;
        m_stream = stream;
    }

    internal int NextInt32(
        int minInclusive,
        int maxExclusive
    ) => m_stream.NextInt32(minInclusive, maxExclusive);
}
