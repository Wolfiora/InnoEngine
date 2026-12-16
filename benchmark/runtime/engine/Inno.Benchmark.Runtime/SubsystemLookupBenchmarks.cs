using System;
using BenchmarkDotNet.Attributes;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Benchmark.Runtime;

/// <remarks>
/// BenchmarkDotNet derives its generated measurement runner from this class.
/// </remarks>
[MemoryDiagnoser]
public class SubsystemLookupBenchmarks
{
    private EngineHost m_host = null!;
    private RuntimeSession m_session = null!;

    [Params(1, 16, 64)]
    public int subsystemCount;

    [GlobalSetup]
    public void Setup()
    {
        m_host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(SubsystemLookupBenchmarks).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        m_session = m_host.CreateSession(new RuntimeSessionOptions
        {
            applicationID = "bench.lookup",
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createBackends = _ => subsystemCount switch
            {
                1 => [],
                16 => [new Medium()],
                64 => [new Large()],
                _ => throw new ArgumentOutOfRangeException(nameof(subsystemCount))
            }
        });
    }

    [Benchmark]
    public IMarker ResolveInterface() => m_session.modules.Get<IMarker>();

    [GlobalCleanup]
    public void Cleanup()
    {
        m_session.Dispose();
        m_host.Dispose();
    }

    public interface IMarker;

    [RuntimeModule("bench.lookup.0")]
    private sealed class Marker : RuntimeModule, IMarker;

    private class Medium;
    private sealed class Large : Medium;

    [RuntimeModule("bench.lookup.1", backend = typeof(Medium))]
    private sealed class Filler1 : RuntimeModule;

    [RuntimeModule("bench.lookup.2", backend = typeof(Medium))]
    private sealed class Filler2 : RuntimeModule;

    [RuntimeModule("bench.lookup.3", backend = typeof(Medium))]
    private sealed class Filler3 : RuntimeModule;

    [RuntimeModule("bench.lookup.4", backend = typeof(Medium))]
    private sealed class Filler4 : RuntimeModule;

    [RuntimeModule("bench.lookup.5", backend = typeof(Medium))]
    private sealed class Filler5 : RuntimeModule;

    [RuntimeModule("bench.lookup.6", backend = typeof(Medium))]
    private sealed class Filler6 : RuntimeModule;

    [RuntimeModule("bench.lookup.7", backend = typeof(Medium))]
    private sealed class Filler7 : RuntimeModule;

    [RuntimeModule("bench.lookup.8", backend = typeof(Medium))]
    private sealed class Filler8 : RuntimeModule;

    [RuntimeModule("bench.lookup.9", backend = typeof(Medium))]
    private sealed class Filler9 : RuntimeModule;

    [RuntimeModule("bench.lookup.10", backend = typeof(Medium))]
    private sealed class Filler10 : RuntimeModule;

    [RuntimeModule("bench.lookup.11", backend = typeof(Medium))]
    private sealed class Filler11 : RuntimeModule;

    [RuntimeModule("bench.lookup.12", backend = typeof(Medium))]
    private sealed class Filler12 : RuntimeModule;

    [RuntimeModule("bench.lookup.13", backend = typeof(Medium))]
    private sealed class Filler13 : RuntimeModule;

    [RuntimeModule("bench.lookup.14", backend = typeof(Medium))]
    private sealed class Filler14 : RuntimeModule;

    [RuntimeModule("bench.lookup.15", backend = typeof(Medium))]
    private sealed class Filler15 : RuntimeModule;

    [RuntimeModule("bench.lookup.16", backend = typeof(Large))]
    private sealed class Filler16 : RuntimeModule;

    [RuntimeModule("bench.lookup.17", backend = typeof(Large))]
    private sealed class Filler17 : RuntimeModule;

    [RuntimeModule("bench.lookup.18", backend = typeof(Large))]
    private sealed class Filler18 : RuntimeModule;

    [RuntimeModule("bench.lookup.19", backend = typeof(Large))]
    private sealed class Filler19 : RuntimeModule;

    [RuntimeModule("bench.lookup.20", backend = typeof(Large))]
    private sealed class Filler20 : RuntimeModule;

    [RuntimeModule("bench.lookup.21", backend = typeof(Large))]
    private sealed class Filler21 : RuntimeModule;

    [RuntimeModule("bench.lookup.22", backend = typeof(Large))]
    private sealed class Filler22 : RuntimeModule;

    [RuntimeModule("bench.lookup.23", backend = typeof(Large))]
    private sealed class Filler23 : RuntimeModule;

    [RuntimeModule("bench.lookup.24", backend = typeof(Large))]
    private sealed class Filler24 : RuntimeModule;

    [RuntimeModule("bench.lookup.25", backend = typeof(Large))]
    private sealed class Filler25 : RuntimeModule;

    [RuntimeModule("bench.lookup.26", backend = typeof(Large))]
    private sealed class Filler26 : RuntimeModule;

    [RuntimeModule("bench.lookup.27", backend = typeof(Large))]
    private sealed class Filler27 : RuntimeModule;

    [RuntimeModule("bench.lookup.28", backend = typeof(Large))]
    private sealed class Filler28 : RuntimeModule;

    [RuntimeModule("bench.lookup.29", backend = typeof(Large))]
    private sealed class Filler29 : RuntimeModule;

    [RuntimeModule("bench.lookup.30", backend = typeof(Large))]
    private sealed class Filler30 : RuntimeModule;

    [RuntimeModule("bench.lookup.31", backend = typeof(Large))]
    private sealed class Filler31 : RuntimeModule;

    [RuntimeModule("bench.lookup.32", backend = typeof(Large))]
    private sealed class Filler32 : RuntimeModule;

    [RuntimeModule("bench.lookup.33", backend = typeof(Large))]
    private sealed class Filler33 : RuntimeModule;

    [RuntimeModule("bench.lookup.34", backend = typeof(Large))]
    private sealed class Filler34 : RuntimeModule;

    [RuntimeModule("bench.lookup.35", backend = typeof(Large))]
    private sealed class Filler35 : RuntimeModule;

    [RuntimeModule("bench.lookup.36", backend = typeof(Large))]
    private sealed class Filler36 : RuntimeModule;

    [RuntimeModule("bench.lookup.37", backend = typeof(Large))]
    private sealed class Filler37 : RuntimeModule;

    [RuntimeModule("bench.lookup.38", backend = typeof(Large))]
    private sealed class Filler38 : RuntimeModule;

    [RuntimeModule("bench.lookup.39", backend = typeof(Large))]
    private sealed class Filler39 : RuntimeModule;

    [RuntimeModule("bench.lookup.40", backend = typeof(Large))]
    private sealed class Filler40 : RuntimeModule;

    [RuntimeModule("bench.lookup.41", backend = typeof(Large))]
    private sealed class Filler41 : RuntimeModule;

    [RuntimeModule("bench.lookup.42", backend = typeof(Large))]
    private sealed class Filler42 : RuntimeModule;

    [RuntimeModule("bench.lookup.43", backend = typeof(Large))]
    private sealed class Filler43 : RuntimeModule;

    [RuntimeModule("bench.lookup.44", backend = typeof(Large))]
    private sealed class Filler44 : RuntimeModule;

    [RuntimeModule("bench.lookup.45", backend = typeof(Large))]
    private sealed class Filler45 : RuntimeModule;

    [RuntimeModule("bench.lookup.46", backend = typeof(Large))]
    private sealed class Filler46 : RuntimeModule;

    [RuntimeModule("bench.lookup.47", backend = typeof(Large))]
    private sealed class Filler47 : RuntimeModule;

    [RuntimeModule("bench.lookup.48", backend = typeof(Large))]
    private sealed class Filler48 : RuntimeModule;

    [RuntimeModule("bench.lookup.49", backend = typeof(Large))]
    private sealed class Filler49 : RuntimeModule;

    [RuntimeModule("bench.lookup.50", backend = typeof(Large))]
    private sealed class Filler50 : RuntimeModule;

    [RuntimeModule("bench.lookup.51", backend = typeof(Large))]
    private sealed class Filler51 : RuntimeModule;

    [RuntimeModule("bench.lookup.52", backend = typeof(Large))]
    private sealed class Filler52 : RuntimeModule;

    [RuntimeModule("bench.lookup.53", backend = typeof(Large))]
    private sealed class Filler53 : RuntimeModule;

    [RuntimeModule("bench.lookup.54", backend = typeof(Large))]
    private sealed class Filler54 : RuntimeModule;

    [RuntimeModule("bench.lookup.55", backend = typeof(Large))]
    private sealed class Filler55 : RuntimeModule;

    [RuntimeModule("bench.lookup.56", backend = typeof(Large))]
    private sealed class Filler56 : RuntimeModule;

    [RuntimeModule("bench.lookup.57", backend = typeof(Large))]
    private sealed class Filler57 : RuntimeModule;

    [RuntimeModule("bench.lookup.58", backend = typeof(Large))]
    private sealed class Filler58 : RuntimeModule;

    [RuntimeModule("bench.lookup.59", backend = typeof(Large))]
    private sealed class Filler59 : RuntimeModule;

    [RuntimeModule("bench.lookup.60", backend = typeof(Large))]
    private sealed class Filler60 : RuntimeModule;

    [RuntimeModule("bench.lookup.61", backend = typeof(Large))]
    private sealed class Filler61 : RuntimeModule;

    [RuntimeModule("bench.lookup.62", backend = typeof(Large))]
    private sealed class Filler62 : RuntimeModule;

    [RuntimeModule("bench.lookup.63", backend = typeof(Large))]
    private sealed class Filler63 : RuntimeModule;
}
