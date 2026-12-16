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
        RuntimeModuleFactory[] modules =
        [
            RuntimeModuleFactory.For<Marker>(),
            RuntimeModuleFactory.For<Filler1>(),
            RuntimeModuleFactory.For<Filler2>(),
            RuntimeModuleFactory.For<Filler3>(),
            RuntimeModuleFactory.For<Filler4>(),
            RuntimeModuleFactory.For<Filler5>(),
            RuntimeModuleFactory.For<Filler6>(),
            RuntimeModuleFactory.For<Filler7>(),
            RuntimeModuleFactory.For<Filler8>(),
            RuntimeModuleFactory.For<Filler9>(),
            RuntimeModuleFactory.For<Filler10>(),
            RuntimeModuleFactory.For<Filler11>(),
            RuntimeModuleFactory.For<Filler12>(),
            RuntimeModuleFactory.For<Filler13>(),
            RuntimeModuleFactory.For<Filler14>(),
            RuntimeModuleFactory.For<Filler15>(),
            RuntimeModuleFactory.For<Filler16>(),
            RuntimeModuleFactory.For<Filler17>(),
            RuntimeModuleFactory.For<Filler18>(),
            RuntimeModuleFactory.For<Filler19>(),
            RuntimeModuleFactory.For<Filler20>(),
            RuntimeModuleFactory.For<Filler21>(),
            RuntimeModuleFactory.For<Filler22>(),
            RuntimeModuleFactory.For<Filler23>(),
            RuntimeModuleFactory.For<Filler24>(),
            RuntimeModuleFactory.For<Filler25>(),
            RuntimeModuleFactory.For<Filler26>(),
            RuntimeModuleFactory.For<Filler27>(),
            RuntimeModuleFactory.For<Filler28>(),
            RuntimeModuleFactory.For<Filler29>(),
            RuntimeModuleFactory.For<Filler30>(),
            RuntimeModuleFactory.For<Filler31>(),
            RuntimeModuleFactory.For<Filler32>(),
            RuntimeModuleFactory.For<Filler33>(),
            RuntimeModuleFactory.For<Filler34>(),
            RuntimeModuleFactory.For<Filler35>(),
            RuntimeModuleFactory.For<Filler36>(),
            RuntimeModuleFactory.For<Filler37>(),
            RuntimeModuleFactory.For<Filler38>(),
            RuntimeModuleFactory.For<Filler39>(),
            RuntimeModuleFactory.For<Filler40>(),
            RuntimeModuleFactory.For<Filler41>(),
            RuntimeModuleFactory.For<Filler42>(),
            RuntimeModuleFactory.For<Filler43>(),
            RuntimeModuleFactory.For<Filler44>(),
            RuntimeModuleFactory.For<Filler45>(),
            RuntimeModuleFactory.For<Filler46>(),
            RuntimeModuleFactory.For<Filler47>(),
            RuntimeModuleFactory.For<Filler48>(),
            RuntimeModuleFactory.For<Filler49>(),
            RuntimeModuleFactory.For<Filler50>(),
            RuntimeModuleFactory.For<Filler51>(),
            RuntimeModuleFactory.For<Filler52>(),
            RuntimeModuleFactory.For<Filler53>(),
            RuntimeModuleFactory.For<Filler54>(),
            RuntimeModuleFactory.For<Filler55>(),
            RuntimeModuleFactory.For<Filler56>(),
            RuntimeModuleFactory.For<Filler57>(),
            RuntimeModuleFactory.For<Filler58>(),
            RuntimeModuleFactory.For<Filler59>(),
            RuntimeModuleFactory.For<Filler60>(),
            RuntimeModuleFactory.For<Filler61>(),
            RuntimeModuleFactory.For<Filler62>(),
            RuntimeModuleFactory.For<Filler63>()
        ];
        m_session = m_host.CreateSession(new RuntimeSessionOptions
        {
            applicationID = "bench.lookup",
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createServices = (
                _,
                _
            ) => modules[..subsystemCount]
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

    [RuntimeModule("bench.lookup.1")]
    private sealed class Filler1 : RuntimeModule;

    [RuntimeModule("bench.lookup.2")]
    private sealed class Filler2 : RuntimeModule;

    [RuntimeModule("bench.lookup.3")]
    private sealed class Filler3 : RuntimeModule;

    [RuntimeModule("bench.lookup.4")]
    private sealed class Filler4 : RuntimeModule;

    [RuntimeModule("bench.lookup.5")]
    private sealed class Filler5 : RuntimeModule;

    [RuntimeModule("bench.lookup.6")]
    private sealed class Filler6 : RuntimeModule;

    [RuntimeModule("bench.lookup.7")]
    private sealed class Filler7 : RuntimeModule;

    [RuntimeModule("bench.lookup.8")]
    private sealed class Filler8 : RuntimeModule;

    [RuntimeModule("bench.lookup.9")]
    private sealed class Filler9 : RuntimeModule;

    [RuntimeModule("bench.lookup.10")]
    private sealed class Filler10 : RuntimeModule;

    [RuntimeModule("bench.lookup.11")]
    private sealed class Filler11 : RuntimeModule;

    [RuntimeModule("bench.lookup.12")]
    private sealed class Filler12 : RuntimeModule;

    [RuntimeModule("bench.lookup.13")]
    private sealed class Filler13 : RuntimeModule;

    [RuntimeModule("bench.lookup.14")]
    private sealed class Filler14 : RuntimeModule;

    [RuntimeModule("bench.lookup.15")]
    private sealed class Filler15 : RuntimeModule;

    [RuntimeModule("bench.lookup.16")]
    private sealed class Filler16 : RuntimeModule;

    [RuntimeModule("bench.lookup.17")]
    private sealed class Filler17 : RuntimeModule;

    [RuntimeModule("bench.lookup.18")]
    private sealed class Filler18 : RuntimeModule;

    [RuntimeModule("bench.lookup.19")]
    private sealed class Filler19 : RuntimeModule;

    [RuntimeModule("bench.lookup.20")]
    private sealed class Filler20 : RuntimeModule;

    [RuntimeModule("bench.lookup.21")]
    private sealed class Filler21 : RuntimeModule;

    [RuntimeModule("bench.lookup.22")]
    private sealed class Filler22 : RuntimeModule;

    [RuntimeModule("bench.lookup.23")]
    private sealed class Filler23 : RuntimeModule;

    [RuntimeModule("bench.lookup.24")]
    private sealed class Filler24 : RuntimeModule;

    [RuntimeModule("bench.lookup.25")]
    private sealed class Filler25 : RuntimeModule;

    [RuntimeModule("bench.lookup.26")]
    private sealed class Filler26 : RuntimeModule;

    [RuntimeModule("bench.lookup.27")]
    private sealed class Filler27 : RuntimeModule;

    [RuntimeModule("bench.lookup.28")]
    private sealed class Filler28 : RuntimeModule;

    [RuntimeModule("bench.lookup.29")]
    private sealed class Filler29 : RuntimeModule;

    [RuntimeModule("bench.lookup.30")]
    private sealed class Filler30 : RuntimeModule;

    [RuntimeModule("bench.lookup.31")]
    private sealed class Filler31 : RuntimeModule;

    [RuntimeModule("bench.lookup.32")]
    private sealed class Filler32 : RuntimeModule;

    [RuntimeModule("bench.lookup.33")]
    private sealed class Filler33 : RuntimeModule;

    [RuntimeModule("bench.lookup.34")]
    private sealed class Filler34 : RuntimeModule;

    [RuntimeModule("bench.lookup.35")]
    private sealed class Filler35 : RuntimeModule;

    [RuntimeModule("bench.lookup.36")]
    private sealed class Filler36 : RuntimeModule;

    [RuntimeModule("bench.lookup.37")]
    private sealed class Filler37 : RuntimeModule;

    [RuntimeModule("bench.lookup.38")]
    private sealed class Filler38 : RuntimeModule;

    [RuntimeModule("bench.lookup.39")]
    private sealed class Filler39 : RuntimeModule;

    [RuntimeModule("bench.lookup.40")]
    private sealed class Filler40 : RuntimeModule;

    [RuntimeModule("bench.lookup.41")]
    private sealed class Filler41 : RuntimeModule;

    [RuntimeModule("bench.lookup.42")]
    private sealed class Filler42 : RuntimeModule;

    [RuntimeModule("bench.lookup.43")]
    private sealed class Filler43 : RuntimeModule;

    [RuntimeModule("bench.lookup.44")]
    private sealed class Filler44 : RuntimeModule;

    [RuntimeModule("bench.lookup.45")]
    private sealed class Filler45 : RuntimeModule;

    [RuntimeModule("bench.lookup.46")]
    private sealed class Filler46 : RuntimeModule;

    [RuntimeModule("bench.lookup.47")]
    private sealed class Filler47 : RuntimeModule;

    [RuntimeModule("bench.lookup.48")]
    private sealed class Filler48 : RuntimeModule;

    [RuntimeModule("bench.lookup.49")]
    private sealed class Filler49 : RuntimeModule;

    [RuntimeModule("bench.lookup.50")]
    private sealed class Filler50 : RuntimeModule;

    [RuntimeModule("bench.lookup.51")]
    private sealed class Filler51 : RuntimeModule;

    [RuntimeModule("bench.lookup.52")]
    private sealed class Filler52 : RuntimeModule;

    [RuntimeModule("bench.lookup.53")]
    private sealed class Filler53 : RuntimeModule;

    [RuntimeModule("bench.lookup.54")]
    private sealed class Filler54 : RuntimeModule;

    [RuntimeModule("bench.lookup.55")]
    private sealed class Filler55 : RuntimeModule;

    [RuntimeModule("bench.lookup.56")]
    private sealed class Filler56 : RuntimeModule;

    [RuntimeModule("bench.lookup.57")]
    private sealed class Filler57 : RuntimeModule;

    [RuntimeModule("bench.lookup.58")]
    private sealed class Filler58 : RuntimeModule;

    [RuntimeModule("bench.lookup.59")]
    private sealed class Filler59 : RuntimeModule;

    [RuntimeModule("bench.lookup.60")]
    private sealed class Filler60 : RuntimeModule;

    [RuntimeModule("bench.lookup.61")]
    private sealed class Filler61 : RuntimeModule;

    [RuntimeModule("bench.lookup.62")]
    private sealed class Filler62 : RuntimeModule;

    [RuntimeModule("bench.lookup.63")]
    private sealed class Filler63 : RuntimeModule;
}
