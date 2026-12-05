using System;
using Inno.Core.Execution;
using Inno.Core.Mathematics;

namespace Inno.Runtime;

internal sealed class RuntimeRandom
{
    private static readonly ExecutionSlot<RuntimeRandom> CURRENT_SCOPE = new("random");
    private readonly RandomStream m_stream;

    internal RuntimeRandom(int seed)
    {
        this.seed = seed;
        m_stream = new RandomStream(seed);
    }

    internal static RuntimeRandom current => CURRENT_SCOPE.current;

    internal int seed { get; }

    internal IDisposable EnterScope() => CURRENT_SCOPE.Enter(this, threadAffine: true);

    internal float NextSingle() => m_stream.NextSingle();

    internal int NextInt32(
        int minInclusive,
        int maxExclusive
    ) => m_stream.NextInt32(minInclusive, maxExclusive);
}
