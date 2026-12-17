using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Inno.Tooling.Architecture.Integration.Tests;

[Collection("Architecture diagnostics")]
public sealed class OwnershipCommandTests : IDisposable
{
    private const string JOBS = "src/foundation/core/Inno.Core.Jobs";
    private const string PROBE = "src/foundation/core/Inno.Core.Probe";
    private const string TESTS = "tests/foundation/core/Inno.Core.Probe.Tests";

    private readonly string m_root = Directory.CreateTempSubdirectory("InnoOwnership").FullName;

    public OwnershipCommandTests()
    {
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
    }

    [Fact]
    public void VerifyReportsWorkCreationInsideWrappersAndMethodGroups()
    {
        Write(PROBE, "Probe.cs", """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using static System.Threading.Tasks.Task;
            using Worker = System.Threading.Thread;
            using Child = System.Diagnostics.Process;
            namespace Inno.Core.Jobs;
            internal sealed class Probe
            {
                private Worker Spawn() => new(() => {});
                private void Start(Worker worker) => worker.Start();
                private Task Dispatch() => Run(() => {});
                private Task Wrap() => Task.Factory.StartNew(() => {});
                private Task<int> Compute() => new TaskFactory<int>().StartNew(() => 1);
                private void Loop() => global::System.Threading.Tasks.Parallel.For(0, 4, _ => {});
                private Action Queue() => () => ThreadPool.UnsafeQueueUserWorkItem(_ => {}, null);
                private Child Launch() => Child.Start("tool");
                private Child Create() => new Child();
                private bool Start(Child child) => child.Start();
                private Func<Action, Task> Schedule() => Task.Run;
            }
            """);

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only");

        Assert.Equal(1, code);
        string[] work = Findings(output, "R03");
        Assert.Equal(11, work.Length);
        Assert.Contains(work, line => line.Contains("System.Threading.Thread.Start", StringComparison.Ordinal));
        Assert.Contains(work, line => line.Contains("System.Threading.Tasks.Parallel.For", StringComparison.Ordinal));
        Assert.Contains(work, line => line.Contains("System.Threading.ThreadPool.UnsafeQueueUserWorkItem", StringComparison.Ordinal));
        Assert.Equal(2, work.Count(line => line.Contains("Task.Run", StringComparison.Ordinal)));
        Assert.Equal(2, work.Count(line => line.Contains(".StartNew", StringComparison.Ordinal)));
        Assert.Equal(3, work.Count(line => line.Contains("System.Diagnostics.Process", StringComparison.Ordinal)));
    }

    [Fact]
    public void VerifyAllowsJobsImplementationAndDistinguishesObservationAndLookalikes()
    {
        Write(JOBS, "Worker.cs", """
            using System.Threading.Tasks;
            namespace Inno.Core.Jobs;
            internal sealed class Worker
            {
                internal Task Queue() => Task.Run(() => {});
            }
            """);
        Write(PROBE, "Probe.cs", """
            using System.Threading;
            using System.Diagnostics;
            namespace Inno.Core.Probe;
            internal sealed class Probe
            {
                private void Observe(Process process)
                {
                    Thread.Yield();
                    _ = Thread.CurrentThread;
                    _ = process.WaitForExitAsync();
                    _ = new ProcessStartInfo();
                    _ = System.Threading.Tasks.Task.CompletedTask;
                    new Task().Run();
                }
                private sealed class Task { public void Run() {} }
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only");

        Assert.Empty(Findings(output, "R03"));
    }

    [Fact]
    public void VerifyIncludesPrivatePartialMembersAndRetainedObjectsOutsideTheChangedPaths()
    {
        Write(PROBE, "Probe.cs", """
            using System;
            using Ambient = System.Threading.AsyncLocal<string>;
            namespace Inno.Core.Probe;
            internal static partial class Probe
            {
                private static readonly Ambient ACTIVE = new();
                private static event Action Changed;
                [ThreadStatic] private static int m_id;
                private static int count { get; set; }
            }
            """);
        Write(PROBE, "Probe.Hidden.cs", """
            using Buffer = System.Collections.Generic.List<int>;
            namespace Inno.Core.Probe;
            internal static partial class Probe
            {
                private static readonly Buffer CACHE = new();
                private static readonly System.Action HANDLER = () => {};
                private static int Compute() => 42;
            }
            """);
        string paths = Path.Combine(m_root, "changed.txt");
        File.WriteAllText(paths, PROBE + "/Probe.cs");

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--paths-from", paths);

        Assert.Equal(1, code);
        string[] storage = Findings(output, "R02");
        Assert.Equal(7, storage.Length);
        Assert.Equal(2, storage.Count(line => line.Contains("ambient storage", StringComparison.Ordinal)));
        Assert.Equal(2, storage.Count(line => line.Contains("mutable referent", StringComparison.Ordinal)));
        Assert.Contains("Static events", output, StringComparison.Ordinal);
        Assert.Contains("Static property", output, StringComparison.Ordinal);
        Assert.Contains("Probe.Compute()", output, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyAllowsOrdinaryStaticMembersAndFrameworkPropertyRegistrations()
    {
        Write(PROBE, "Probe.cs", """
            namespace Inno.Core.Probe;
            internal sealed class Probe
            {
                private static readonly object PROPERTY = new();
                private static readonly System.Collections.Immutable.ImmutableArray<int> VALUES = [1, 2];
                private static readonly System.Lazy<object> LOCK = new(() => new object());
                internal static readonly StyledProperty<double> INDENT = StyledProperty<double>.Register();
                static Probe() { Register(PROPERTY); }
                private static void Register(object key) {}
                public static int count => VALUES.Length;
                public static Probe Create() => new();
                public double indent { get; set; }
            }
            internal sealed class StyledProperty<T>
            {
                private StyledProperty() {}
                public T defaultValue { get; init; }
                public static StyledProperty<T> Register() => new();
            }
            internal sealed class Catalog
            {
                private Catalog(int revision) => this.revision = revision;
                public int revision { get; }
                public static Catalog empty { get; } = new(0);
                public static Catalog Create(int revision) => new Catalog(revision);
            }
            internal sealed class Context
            {
                private Context(string value) {}
                public static Context empty { get; } = new("");
                public Context With(string value) => new(value);
            }
            internal static class CommandIDs { public const string OPEN = "open"; }
            internal static class Percentage
            {
                internal static int Clamp(int value) => System.Math.Clamp(value, 0, 100);
                internal static double ToFraction(int value) => Clamp(value) / 100.0;
            }
            internal static class TextExtensions
            {
                public static bool HasContent(this string text) => !string.IsNullOrWhiteSpace(text);
            }
            internal static class NativeMethods
            {
                [System.Runtime.InteropServices.DllImport("example")]
                internal static extern int ReadVersion();
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        Assert.Empty(Findings(output, "R02"));
    }

    [Fact]
    public void VerifyRejectsSingletonStorageEvenWhenReadonlyOrLazy()
    {
        Write(PROBE, "Probe.cs", """
            namespace Inno.Core.Probe;
            internal sealed class Probe
            {
                private Probe() {}
                internal static readonly Probe SHARED = new();
                internal static readonly System.Lazy<Probe> DEFERRED = new(() => new Probe());
                public static Probe instance { get; } = new();
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        string[] findings = Findings(output, "R02");
        Assert.Equal(4, findings.Length);
        Assert.Equal(3, findings.Count(line => line.Contains("Static singleton storage", StringComparison.Ordinal)));
        Assert.Single(findings, line => line.Contains("only static members", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyFollowsSingletonStorageThroughInterfacesAndPartialAccessors()
    {
        Write(PROBE, "Service.cs", """
            namespace Inno.Core.Probe;
            internal interface IService {}
            internal sealed partial class Service : IService
            {
                private Service() {}
                private static readonly IService OWNER = new Service();
                private static readonly System.Lazy<IService> DEFERRED = new(() => new Service());
                private static IService pending;
            }
            """);
        Write(PROBE, "Access.cs", """
            namespace Inno.Core.Probe;
            internal sealed partial class Service
            {
                public static IService instance => pending ??= new Service();
                internal static IService shared => OWNER;
                internal static IService lazy => DEFERRED.Value;
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        string[] storage = Findings(output, "R02");
        Assert.Equal(4, storage.Length);
        Assert.Single(storage, line => line.Contains("only static members", StringComparison.Ordinal));
        Assert.Contains(storage, line => line.Contains("Service.OWNER", StringComparison.Ordinal));
        Assert.Contains(storage, line => line.Contains("Service.DEFERRED", StringComparison.Ordinal));
        Assert.Contains(storage, line => line.Contains("Service.pending", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyChecksInstanceOwnershipAcrossDeclarations()
    {
        Write(PROBE, "Commands.cs", """
            namespace Inno.Core.Probe;
            internal sealed partial class Commands
            {
                private Commands() {}
                internal sealed class Entry { public int value { get; init; } }
            }
            internal sealed partial class Session
            {
                public const string KEY = "session";
            }
            internal sealed class Names { public const string NAME = "probe"; }
            internal readonly struct Keys { public const string KEY = "key"; }
            internal abstract class Factory { protected static int Create() => 1; }
            """);
        Write(PROBE, "Commands.More.cs", """
            namespace Inno.Core.Probe;
            internal sealed partial class Commands
            {
                internal static void Submit() {}
                private void Unused() {}
            }
            internal sealed partial class Session
            {
                public string name { get; init; } = KEY;
            }
            """);

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        Assert.Equal(1, code);
        string[] failures = Findings(output, "R02");
        Assert.Equal(4, failures.Length);
        Assert.Contains(failures, line => line.Contains("Probe.Commands", StringComparison.Ordinal));
        Assert.Contains(failures, line => line.Contains("Probe.Names", StringComparison.Ordinal));
        Assert.Contains(failures, line => line.Contains("Probe.Keys", StringComparison.Ordinal));
        Assert.Contains(failures, line => line.Contains("Probe.Factory", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyRejectsStoredStateAndMixedRolesRegardlessOfTypeName()
    {
        Write(PROBE, "Probe.cs", """
            namespace Inno.Core.Probe;
            internal static class Empty {}
            internal static class CommandIDs
            {
                public const string OPEN = "open";
                public static int Size(string value) => value.Length;
            }
            internal static class Timing
            {
                public static int Elapsed(int start) => System.Environment.TickCount - start;
            }
            internal static class Writer
            {
                public static int Set(int[] values) => values[0] = 1;
            }
            internal sealed class Ledger
            {
                public int revision { get; }
                private static readonly System.Collections.Generic.List<string> NAMES = [];
                public static event System.Action changed;
                public static int total { get; private set; }
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        string[] errors = Findings(output, "R02");
        Assert.Contains(errors, line => line.Contains("Probe.Empty", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Probe.CommandIDs", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Timing.Elapsed", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Writer.Set", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Ledger.NAMES", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Ledger.changed", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Ledger.total", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyUsesTheSelectedEntryPointAndReservesManagerBeforeRoleChecks()
    {
        Write(PROBE, "Program.cs", """
            namespace Inno.Core.Probe;
            internal static class Program { private static int Main(string[] args) => args.Length; }
            internal static class Alternate { private static int Main(string[] args) => args.Length; }
            internal static class IndexManager { public const string NAME = "index"; }
            internal interface IIndexManager {}
            """);
        File.WriteAllText(Path.Combine(m_root, PROBE, "Inno.Core.Probe.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <StartupObject>Inno.Core.Probe.Program</StartupObject>
              </PropertyGroup>
            </Project>
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        string[] errors = Findings(output, "R02");
        Assert.DoesNotContain(errors, line => line.Contains("Program.Main", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Alternate.Main", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Probe.IndexManager", StringComparison.Ordinal));
        Assert.Contains(errors, line => line.Contains("Probe.IIndexManager", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyIncludesHandwrittenTestsAndBenchmarksInStaticOwnership()
    {
        Write("tests/support/Inno.Testing.Probe", "Helper.cs", """
            namespace Inno.Testing.Probe;
            internal static class TestHelper { internal static int Read() => 1; }
            """);
        Write("benchmark/Inno.Benchmark.Probe", "Helper.cs", """
            namespace Inno.Benchmark.Probe;
            internal static class BenchmarkHelper { internal static int read() => 2; }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        string[] failures = Findings(output, "R02");
        Assert.Contains(failures, line => line.Contains("TestHelper.Read()", StringComparison.Ordinal));
        Assert.Contains(failures, line => line.Contains("BenchmarkHelper.read()", StringComparison.Ordinal));
        Assert.Contains(Findings(output, "NM-03"), line => line.Contains("benchmark/", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyEnforcesOwnershipInHandwrittenToolingThatEmitsGeneratedSource()
    {
        Write("tools/Inno.Tooling.Probe", "Emitter.cs", """
            namespace Inno.Tooling.Probe;
            internal static class Emitter
            {
                internal static string Header() => "// <auto-generated>";
            }
            """);
        Write("tools/Inno.Tooling.Probe", "Helper.cs", """
            namespace Inno.Tooling.Probe;
            internal static class Helper { internal static int Read() => 1; }
            """);
        Write("tools/Inno.Tooling.Probe", "Output.cs", """
            // <auto-generated>
            namespace Inno.Tooling.Probe;
            internal static class Output { internal static int Read() => 2; }
            """);

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        Assert.Equal(1, code);
        string[] failures = Findings(output, "R02");
        Assert.Equal(2, failures.Length);
        Assert.Contains(failures, line => line.Contains("Emitter.Header()", StringComparison.Ordinal));
        Assert.Contains(failures, line => line.Contains("Helper.Read()", StringComparison.Ordinal));
        Assert.DoesNotContain("Standalone tooling inventory", output, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyDetectsAmbientWritesThroughAliasedFrameworkSymbols()
    {
        Write(PROBE, "Probe.cs", """
            using System.Threading;
            using Context = System.AppContext;
            namespace Inno.Core.Probe;
            internal sealed class Probe
            {
                internal void Store(object value)
                {
                    Thread.SetData(Thread.GetNamedDataSlot("name"), value);
                    Context.SetData("name", value);
                    SetData("name", value);
                }
                private void SetData(string name, object value) {}
            }
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only");

        Assert.Equal(2, Findings(output, "R02").Length);
        Assert.Contains("System.Threading.Thread.SetData", output, StringComparison.Ordinal);
        Assert.Contains("System.AppContext.SetData", output, StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyRejectsDuplicateConstructionAndMissingRuntimeEvidence()
    {
        Write(PROBE, "ProbeManager.cs", """
            namespace Inno.Core.Probe;
            /// <remarks><lifetime scope="process" tests="Probe.MissingTests"/></remarks>
            internal sealed partial class ProbeManager
            {
                internal static ProbeManager instance { get; } = new();
                private ProbeManager() {}
            }
            """);
        Write(PROBE, "ProbeManager.Hidden.cs", """
            using Alias = Inno.Core.Probe.ProbeManager;
            namespace Inno.Core.Probe;
            internal sealed partial class ProbeManager
            {
                internal ProbeManager(int value) {}
                private Alias Copy() => new Alias();
            }
            """);

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only");

        Assert.Equal(1, code);
        Assert.Contains("private construction", output, StringComparison.Ordinal);
        Assert.Contains("Duplicate or unguarded", output, StringComparison.Ordinal);
        Assert.Contains("lifecycle test class", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("process", 0, true)]
    [InlineData("session", 1)]
    public void VerifyOnlyAllowsProcessStorageWithDeclaredLifecycleTests(
        string scope,
        int failures,
        bool registration = false
    ) {
        Write(PROBE, "ProbeManager.cs", $$"""
            namespace Inno.Core.Probe;
            /// <remarks><lifetime scope="{{scope}}" tests="Probe.LifecycleTests"/></remarks>
            internal sealed partial class ProbeManager
            {
                private ProbeManager() {}
                public int registrations { get; private set; }
                public void Register() => registrations++;
            }
            """);
        Write(
            PROBE,
            "ProbeManager.Storage.cs",
            registration
            ? """
            using System;
            namespace Inno.Core.Probe;
            internal sealed partial class ProbeManager
            {
                private const string KEY = "Probe.Active";
                private readonly object m_registration = new();
                internal static ProbeManager Acquire()
                {
                    lock (AppDomain.CurrentDomain)
                    {
                        if (AppContext.GetData(KEY) is not null)
                        {
                            throw new InvalidOperationException();
                        }
                        var owner = new ProbeManager();
                        AppContext.SetData(KEY, owner.m_registration);
                        return owner;
                    }
                }
            }
            """
            : """
            namespace Inno.Core.Probe;
            internal sealed partial class ProbeManager
            {
                internal static ProbeManager instance { get; } = new();
            }
            """
        );
        Write(TESTS, "LifecycleTests.cs", """
            namespace Probe;
            public sealed class LifecycleTests
            {
                [Xunit.Fact]
                public void RegistersOnce() => Xunit.Assert.Same(
                    Inno.Core.Probe.ProbeManager.instance, Inno.Core.Probe.ProbeManager.instance);
            }
            """);
        const string PROJECT = TESTS + "/Inno.Core.Probe.Tests.csproj";
        File.WriteAllText(Path.Combine(m_root, PROJECT), """
            <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup>
                <ItemGroup>
                    <ProjectReference Include="../../../../src/foundation/core/Inno.Core.Probe/Inno.Core.Probe.csproj" />
                </ItemGroup>
            </Project>
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--strict-ownership");

        Assert.Equal(failures, Findings(output, "R02").Length);
        var evidence = new ManagerLifecycleTests(m_root);
        Assert.Equal("Probe.LifecycleTests.RegistersOnce", Assert.Single(evidence.Resolve([PROBE + "/ProbeManager.cs"])[PROJECT]));
    }

    [Fact]
    public void VerifyDistinguishesForwardingFromUnrelatedStaticComputation()
    {
        const string EXECUTION = "src/foundation/core/Inno.Core.Execution";
        Write(EXECUTION, "ExecutionSlot.cs", """
            namespace Inno.Core.Execution;
            public sealed class ExecutionSlot<T>
            {
                public T current => throw new System.InvalidOperationException();
            }
            public sealed class ExecutionBindingManager
            {
                public static ExecutionBindingManager instance { get; } = new();
                public TValue Resolve<TKey, TValue>() => throw new System.InvalidOperationException();
            }
            """);
        Write(PROBE, "Probe.cs", """
            using Service = Inno.Core.Probe.Binding;
            using Manager = Inno.Core.Execution.ExecutionBindingManager;
            namespace Inno.Core.Probe;
            internal readonly record struct Options(int level)
            {
                internal static Options standard => new(3);
                internal static Options changing => new(System.Environment.TickCount);
            }
            internal sealed class Binding
            {
                internal static Binding current => Manager.instance.Resolve<object, Binding>();
                internal static Inno.Core.Execution.ExecutionSlot<Binding> CreateSlot() => new();
                internal static int ImplicitRead() => current.Read();
                internal static int ExplicitRead(Binding owner) => owner.Read();
                internal bool disposed => false;
                internal int this[int index] => index;
                internal int Read() => 1;
                internal void Write(int value) {}
                internal void Replace(Binding binding) {}
                internal void Configure(Options options) {}
            }
            internal static class Probe
            {
                private const int VALUE = 1;
                internal static int value => Service.current.Read();
                internal static int Read() => value;
                internal static int Forward() { Service owner = Service.current; return owner.Read(); }
                internal static void ForwardValue(int input) => Service.current.Write(input);
                internal static void NestedOwner() => Service.current.Write(Service.current.Read());
                internal static void NestedEffect() => Service.current.Write(System.Console.Read());
                internal static int IndexedEffect() => Service.current[System.Console.Read()];
                internal static int ForwardIndex(int index) => Service.current[index];
                internal static void ConstructOwner() => Service.current.Replace(new Service());
                internal static void AmbientInput() => Service.current.Write(System.Environment.TickCount);
                internal static void ForwardDefault() => Service.current.Configure(Options.standard);
                internal static void ComputedDefault() => Service.current.Configure(Options.changing);
                internal static int ConditionalEffect() => System.Console.Read() > 0 ? value : Forward();
                internal static int Guarded()
                {
                    Service owner = Service.current;
                    if (owner.disposed) throw new System.ObjectDisposedException(nameof(Service));
                    return owner.Read();
                }
                internal static int Resolve() => Manager.instance.Resolve<object, Service>().Read();
                internal static int WrongOwner() => new Manager().Resolve<object, Service>().Read();
                internal static int Match() => Service.current is Service owner ? owner.Read() : throw new System.Exception();
                internal static int SlotEffect() => Service.CreateSlot().current.Read();
                internal static int ThrowEffect() => Service.current is Service owner
                    ? owner.Read() : throw new System.Exception(System.Console.ReadLine());
                internal static int GuardEffect()
                {
                    Service owner = Service.current;
                    if (owner.disposed) throw new System.Exception(System.Console.ReadLine());
                    return owner.Read();
                }
                internal static int Bad() { _ = Service.current; return VALUE; }
                internal static int SideEffect() { var ignored = System.Console.ReadLine(); return Service.current.Read(); }
                internal static System.Func<int> Cache() => Service.current.Read;
            }
            """);
        File.WriteAllText(Path.Combine(m_root, PROBE, "Inno.Core.Probe.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
                <ItemGroup>
                    <ProjectReference Include="../Inno.Core.Execution/Inno.Core.Execution.csproj" />
                </ItemGroup>
            </Project>
            """);

        (_, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only");

        string[] errors = Findings(output, "R02");
        Assert.Contains(errors, line => line.Contains("Binding.ImplicitRead", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, line => line.Contains("Binding.ExplicitRead", StringComparison.Ordinal));
        string[] probe = errors.Where(line => line.Contains(".Probe.Probe.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(13, probe.Length);
        Assert.Contains(probe, line => line.Contains("SlotEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("ThrowEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("GuardEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("NestedEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("IndexedEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("ConstructOwner()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("AmbientInput()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("ComputedDefault()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("ConditionalEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("SideEffect()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("WrongOwner()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("Bad()", StringComparison.Ordinal));
        Assert.Contains(probe, line => line.Contains("Cache()", StringComparison.Ordinal));
    }

    [Fact]
    public void IncrementalComparisonReportsExistingSymbolsAndRejectsAdditionalSites()
    {
        using var baseline = new OwnershipCommandTests();
        const string SOURCE = """
            using System.Threading.Tasks;
            namespace Inno.Core.Probe;
            internal sealed class Probe
            {
                private static readonly Probe INSTANCE = new();
                private Probe() {}
                private void Queue() { _ = Task.Run(() => {}); }
            }
            """;
        baseline.Write(PROBE, "Probe.cs", SOURCE);
        Write(PROBE, "Probe.cs", "\n" + SOURCE.Replace("_ = ", "_ = Task.Run(() => {}); _ = ", StringComparison.Ordinal));

        (int code, string output) = ArchitectureCommandFixture.Run(m_root, "--source-only", "--ownership-base", baseline.m_root);

        Assert.Equal(1, code);
        Assert.StartsWith("Merge-base finding:", Assert.Single(Findings(output, "R02")), StringComparison.Ordinal);
        Assert.Equal(2, Findings(output, "R03").Length);
        Assert.Single(Findings(output, "R03"), line => line.StartsWith("Merge-base finding:", StringComparison.Ordinal));
    }

    public void Dispose() => Directory.Delete(m_root, recursive: true);

    private string[] Findings(
        string output,
        string rule
    ) => output.Split('\n').Where(line => line.Contains($": {rule}:", StringComparison.Ordinal)).ToArray();

    private void Write(
        string owner,
        string file,
        string content
    ) {
        string directory = Directory.CreateDirectory(Path.Combine(m_root, owner)).FullName;
        string project = Path.Combine(directory, Path.GetFileName(owner) + ".csproj");
        if (!File.Exists(project))
        {
            File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        }
        File.WriteAllText(Path.Combine(directory, file), content);
    }
}
