using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Inno.Testing.Validation;

namespace Inno.Tooling.Validation.Integration.Tests;

public sealed class ValidationTestOwnershipTests
{
    [Fact]
    public async Task ManagerLifetimeRequiresPassingExecutionOfTheDeclaredContract()
    {
        using ValidationRepository repository = await ManagedValidationFixture.CreateAsync();
        repository.Write("src/services/input/Inno.Input/ProbeManager.cs", """
            namespace Inno.Input;

            /// <summary>
            /// Owns the active probe for this process.
            /// </summary>
            /// <remarks>
            /// <lifetime scope="process" tests="Inno.Input.Tests.LifecycleTests"/>
            /// </remarks>
            public sealed class ProbeManager
            {
                private ProbeManager() {}

                /// <summary>
                /// Gets the registered probe.
                /// </summary>
                public static ProbeManager instance { get; } = new();
            }

            """);
        const string TEST = "tests/services/input/Inno.Input.Tests/LifecycleTests.cs";
        const string CASES = """
            using Xunit;

            namespace Inno.Input.Tests;

            public sealed class LifecycleTests
            {
                [Fact]
                public void Registered() => Assert.NotNull(ProbeManager.instance);

                [Fact]
                public void RegisteredOnce() => Assert.Same(ProbeManager.instance, ProbeManager.instance);
            }

            """;
        repository.Write(TEST, CASES);
        using (await repository.PlanAsync()) {}
        Assert.Equal(0, await repository.RunAsync());

        repository.Write(
            TEST,
            CASES.ReplaceLineEndings("\n").Replace(
                "[Fact]\n    public void RegisteredOnce()",
                "[Fact(Skip = \"Missing evidence\")]\n    public void RegisteredOnce()",
                StringComparison.Ordinal
            )
        );
        using (await repository.PlanAsync()) {}
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.RunAsync("artifacts/missing"));
        using JsonDocument results = JsonDocument.Parse(File.ReadAllText(repository.PathOf("artifacts/missing/results.json")));
        JsonElement failed = results.RootElement.GetProperty("results")
            .EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "test:" + ManagedValidationFixture.TEST);
        Assert.Contains(
            "R02: Missing passing manager lifecycle evidence: Inno.Input.Tests.LifecycleTests.RegisteredOnce",
            failed.GetProperty("detail").GetString(),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task RealTestFailureReachesTheFinalCheckWithItsOriginalMessage()
    {
        using ValidationRepository repository = await ManagedValidationFixture.CreateAsync();
        repository.Write("tests/services/input/Inno.Input.Tests/Probe.cs", """
            using Xunit;

            namespace Inno.Input.Tests;

            public sealed class Probe
            {
                [Fact]
                public void ReportsTheOriginalFailure() => Assert.Fail("Intentional engine test failure");
            }

            """);
        using JsonDocument selected = await repository.PlanAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.RunAsync());
        using JsonDocument results = JsonDocument.Parse(File.ReadAllText(repository.PathOf("artifacts/run/results.json")));
        Assert.True(
            results.RootElement.GetProperty("failures").GetArrayLength() > 0,
            string.Join(
                Environment.NewLine,
                results.RootElement.GetProperty("results")
                    .EnumerateArray()
                    .Where(item => item.GetProperty("status").GetString() == "Failed")
                    .Select(item => item.GetProperty("detail").GetString())
            )
        );
        Assert.Equal(
            "test-execution",
            Assert.Single(results.RootElement.GetProperty("failures").EnumerateArray()).GetProperty("stage").GetString()
        );
        JsonElement failed = results.RootElement
            .GetProperty("results")
            .EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "test:" + ManagedValidationFixture.TEST);
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("Intentional engine test failure", failed.GetProperty("detail").GetString());
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.EvidenceAsync(repository.PathOf("artifacts/run/results.json")));
    }
}
