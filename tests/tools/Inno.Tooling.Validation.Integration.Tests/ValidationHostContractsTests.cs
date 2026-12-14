using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Inno.Testing.Validation;

namespace Inno.Tooling.Validation.Integration.Tests;

public sealed class ValidationHostContractsTests
{
    private readonly ITestOutputHelper m_output;

    public ValidationHostContractsTests(ITestOutputHelper output)
    {
        m_output = output;
    }

    [Fact]
    public async Task ActualTrxDistinguishesCompiledHostExclusionsFromMissingRequiredExecution()
    {
        using ValidationRepository repository = await ManagedValidationFixture.CreateAsync();
        string currentHost = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        string otherHost = currentHost == "linux" ? "windows" : "linux";
        repository.Write("src/services/input/Inno.Input/ProbeManager.cs", """
            namespace Inno.Input;

            /// <summary>
            /// Owns the active probe for this process.
            /// </summary>
            /// <remarks>
            /// <lifetime scope="process" tests="Inno.Input.Tests.HostContractProbe"/>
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
        string source = $$"""
            using System;
            using System.Runtime.Versioning;
            using Xunit;

            namespace Inno.Input.Tests;

            [SupportedOSPlatform("{{otherHost}}")]
            public sealed class HostContractProbe
            {
                [Fact(Skip = "The declared host is unavailable in this matrix cell.")]
                public void UnsupportedHost() => Assert.Fail("This case must not execute on another host.");

                [Fact]
                [SupportedOSPlatform("{{currentHost}}")]
                public void RequiredHost() => Assert.NotNull(Inno.Input.ProbeManager.instance);

                [Fact]
                public void ExistingGuard()
                {
                    if (!OperatingSystem.IsOSPlatform("{{otherHost}}")) return;
                    Assert.True(true);
                }
            }

            """;
        const string PROBE = "tests/services/input/Inno.Input.Tests/HostContractProbe.cs";
        repository.Write(PROBE, source);
        using (JsonDocument plan = await repository.PlanAsync())
        {
            Assert.False(plan.RootElement.GetProperty("contexts").TryGetProperty("native", out _));
            JsonElement input = plan.RootElement.GetProperty("checks")
                .EnumerateArray()
                .Single(static check => (
                    check.GetProperty("kind").GetString() == "test"
                    && check.GetProperty("owner").GetString() == ManagedValidationFixture.TEST
                ));
            Assert.Contains(
                input.GetProperty("lifecycleMethods").EnumerateArray(),
                static method => method.GetString() == "Inno.Input.Tests.HostContractProbe.UnsupportedHost"
            );
        }
        try
        {
            Assert.Equal(0, await repository.RunAsync());
        }
        catch
        {
            foreach (string file in Directory.EnumerateFiles(repository.PathOf("artifacts/run"), "*", SearchOption.TopDirectoryOnly)
                .Where(static path => path.EndsWith(".log", StringComparison.Ordinal) || Path.GetFileName(path) == "results.json")
            ) {
                m_output.WriteLine(Path.GetFileName(file) + "\n" + File.ReadAllText(file));
            }
            throw;
        }
        string[] progress = File.ReadAllLines(repository.PathOf("artifacts/run/managed-trx/test-progress.log"));
        Assert.Contains("Inno.Input.Tests.HostContractProbe.ExistingGuard", progress);
        Assert.Contains("Inno.Input.Tests.HostContractProbe.RequiredHost", progress);
        Assert.Contains("Inno.Input.Tests.HostContractProbe.UnsupportedHost", progress);
        using (JsonDocument receipt = JsonDocument.Parse(
            File.ReadAllText(repository.PathOf("artifacts/run/managed-trx/host-contracts.json"))
        )) {
            string[] excluded = receipt.RootElement.GetProperty("tests/services/input/Inno.Input.Tests/Inno.Input.Tests.csproj")
                .EnumerateArray()
                .Select(static item => item.GetString()!)
                .ToArray();
            Assert.Equal(2, excluded.Length);
            Assert.Contains(excluded, static item => item.Contains("UnsupportedHost", StringComparison.Ordinal));
            Assert.Contains(excluded, static item => item.Contains("ExistingGuard", StringComparison.Ordinal));
            Assert.DoesNotContain(excluded, static item => item.Contains("RequiredHost", StringComparison.Ordinal));
        }

        repository.Write(
            PROBE,
            source.Replace(
                "public void UnsupportedHost()",
                "[SupportedOSPlatform(\"" + currentHost + "\")]\n    public void UnsupportedHost()",
                StringComparison.Ordinal
            )
        );
        using (await repository.PlanAsync()) { }
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.RunAsync(output: "artifacts/required-host"));
        Assert.Contains(
            "Required test was skipped",
            File.ReadAllText(repository.PathOf("artifacts/required-host/results.json")),
            StringComparison.Ordinal
        );

        repository.Write(PROBE, source.Replace("[SupportedOSPlatform(\"" + otherHost + "\")]\n", string.Empty, StringComparison.Ordinal));
        using (await repository.PlanAsync()) { }
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.RunAsync(output: "artifacts/undeclared-skip"));
        Assert.Contains(
            "Required test was skipped",
            File.ReadAllText(repository.PathOf("artifacts/undeclared-skip/results.json")),
            StringComparison.Ordinal
        );
    }
}
