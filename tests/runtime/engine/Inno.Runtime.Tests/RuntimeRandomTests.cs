using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Runtime;

namespace Inno.Runtime.Tests;

public sealed class RuntimeRandomTests
{
    [Fact]
    public void SeededSessionsReproduceTheirOwnStreams()
    {
        using EngineHost host = CreateHost();
        using RuntimeSession first = host.CreateSession(CreateOptions(42));
        using RuntimeSession replay = host.CreateSession(CreateOptions(42));
        using RuntimeSession other = host.CreateSession(CreateOptions(7));
        Assert.Equal(42, first.randomSeed);
        List<float> expected = Draw(first, 16);
        Assert.Equal(expected, Draw(replay, 16));
        Assert.NotEqual(expected, Draw(other, 16));
        using (first.EnterExecutionScope())
        {
            Assert.Equal(42, Random.seed);
            for (int index = 0; index < 1000; index++)
            {
                float value = Random.value;
                Assert.InRange(value, 0f, 0.99999994f);
                Assert.InRange(Random.Range(-3, 4), -3, 3);
                Assert.InRange(Random.Range(-1.5f, 1.5f), -1.5f, 1.4999999f);
                Assert.True(Random.insideUnitCircle.Length() <= 1f);
                Assert.Equal(1f, Random.onUnitCircle.Length(), precision: 5);
            }
            Assert.Equal(5, Random.Range(5, 5));
            Assert.Equal(int.MinValue, Random.Range(int.MinValue, int.MinValue + 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Random.Range(2, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Random.Range(0f, float.NaN));
        }
    }

    [Fact]
    public void UnseededSessionsReportTheirEntropySeedAndRejectForeignThreads()
    {
        using EngineHost host = CreateHost();
        using RuntimeSession session = host.CreateSession(CreateOptions(null));
        using RuntimeSession replay = host.CreateSession(CreateOptions(session.randomSeed));
        Assert.Equal(Draw(session, 8), Draw(replay, 8));
        Assert.Throws<InvalidOperationException>(() => _ = Random.value);
        using (session.EnterExecutionScope())
        {
            Assert.Throws<InvalidOperationException>(() => Task.Run(() => Random.value).GetAwaiter().GetResult());
        }
    }

    private static List<float> Draw(
        RuntimeSession session,
        int count
    ) {
        using IDisposable scope = session.EnterExecutionScope();
        var values = new List<float>(count);
        for (int index = 0; index < count; index++)
        {
            values.Add(Random.value);
        }
        return values;
    }

    private static EngineHost CreateHost()
        => new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeRandomTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();

    private static RuntimeSessionOptions CreateOptions(int? seed)
        => new()
    {
        kind = RuntimeSessionKind.Play,
        applicationID = "random",
        randomSeed = seed,
        jobExecutionMode = RuntimeJobExecutionMode.SingleThread
    };
}
