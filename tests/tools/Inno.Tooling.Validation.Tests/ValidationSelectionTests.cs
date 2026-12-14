using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.IO;
using Inno.Testing.Source;
using Inno.Testing.Validation;
using Inno.Tooling.Validation;

namespace Inno.Tooling.Validation.Tests;

[Collection(nameof(ValidationPlanFixture))]
public sealed class ValidationSelectionTests : ValidationPlanFixture
{
    [Fact]
    public async Task ManagerChangesSelectLifecycleEvidenceAndBindComparisonToTheMergeBase()
    {
        using var repository = new ValidationRepository();
        repository.Write("src/Example/ProbeManager.cs", """
            namespace Example;
            /// <remarks><lifetime scope="session" tests="Example.Tests.LifecycleTests"/></remarks>
            internal sealed class ProbeManager
            {
                private ProbeManager() {}
            }
            """);
        repository.Write("tests/Example.Tests/LifecycleTests.cs", """
            namespace Example.Tests;
            public sealed class LifecycleTests
            {
                [Xunit.Fact]
                public void RevokesBeforeDisposal() {}
            }
            """);

        using JsonDocument plan = await repository.PlanAsync();

        JsonElement[] checks = plan.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        JsonElement architecture = checks.Single(check => check.GetProperty("kind").GetString() == "architecture");
        Assert.Equal(plan.RootElement.GetProperty("baseline").GetString(), architecture.GetProperty("ownershipBase").GetString());
        JsonElement test = checks.Single(check => check.GetProperty("kind").GetString() == "test");
        Assert.Equal(JsonValueKind.Null, test.GetProperty("exclusion").ValueKind);
        Assert.Equal("Example.Tests.LifecycleTests.RevokesBeforeDisposal", test.GetProperty("lifecycleMethods")[0].GetString());
    }

    [Fact]
    public async Task BuildDefinitionAffectsOnlyTheEntryThatImportsIt()
    {
        using var repository = new ValidationRepository();
        repository.Write("src/Example/Optional.props", "<Project />");
        repository.Write(
            "src/Example/Example.csproj",
            ValidationRepository.Project("""
            <Import Project="Optional.props" Condition="'$(UseOptionalDefinition)' == 'true' and Exists('Optional.props')" />
            """)
        );
        repository.Write(
            "tests/Enabled/Enabled.csproj",
            ValidationRepository.Project("""
            <PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>domain</InnoValidationLayer></PropertyGroup>
            <ItemGroup><ProjectReference Include="../../src/Example/Example.csproj" AdditionalProperties="UseOptionalDefinition=true" /></ItemGroup>
            """)
        );
        repository.Write(
            "tools/Inno.Tooling.Validation/Inno.Tooling.Validation.csproj",
            ValidationRepository.Project("""
            <ItemGroup><ProjectReference Include="../../src/Example/Example.csproj" /></ItemGroup>
            """)
        );
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Register distinct SDK entries");
        repository.Write("src/Example/Optional.props", "<Project><PropertyGroup><ExampleValue>2</ExampleValue></PropertyGroup></Project>");
        using JsonDocument plan = await repository.PlanAsync();
        Dictionary<string, JsonElement> tests = plan.RootElement.GetProperty("checks")
            .EnumerateArray()
            .Where(check => check.GetProperty("kind").GetString() == "test")
            .ToDictionary(check => check.GetProperty("owner").GetString()!);
        Assert.Equal(JsonValueKind.Null, tests["tests/Enabled/Enabled.csproj"].GetProperty("exclusion").ValueKind);
        Assert.Equal(JsonValueKind.String, tests["tests/Example.Tests/Example.Tests.csproj"].GetProperty("exclusion").ValueKind);
        Assert.Contains(plan.RootElement.GetProperty("diagnostics").EnumerateArray(), reason =>
            reason.GetString()!.Contains("src/Example/Optional.props is consumed by", StringComparison.Ordinal));
        File.Delete(repository.PathOf("src/Example/Optional.props"));
        using JsonDocument removed = await repository.PlanAsync();
        Dictionary<string, JsonElement> afterDelete = removed.RootElement.GetProperty("checks")
            .EnumerateArray()
            .Where(check => check.GetProperty("kind").GetString() == "test")
            .ToDictionary(check => check.GetProperty("owner").GetString()!);
        Assert.Equal(JsonValueKind.Null, afterDelete["tests/Enabled/Enabled.csproj"].GetProperty("exclusion").ValueKind);
        Assert.Equal(JsonValueKind.String, afterDelete["tests/Example.Tests/Example.Tests.csproj"].GetProperty("exclusion").ValueKind);
    }

    [Fact]
    public async Task ConsolePresentationKeepsItsContractsWithoutSelectingBuildIntegration()
    {
        using var repository = new ValidationRepository(TestRepository.GetRoot(typeof(ValidationPlanFixture).Assembly));
        const string STYLE = "src/editor/presentation/Inno.Editor.Avalonia/Panels/Console/AvaloniaConsole.cs";
        string original = File.ReadAllText(repository.PathOf(STYLE));
        string changed = original.Replace("new Thickness(8, 4)", "new Thickness(9, 4)", StringComparison.Ordinal);
        Assert.NotEqual(original, changed);
        repository.Write(STYLE, changed);
        // Consume-only planning establishes scope without fetching source dependencies or preparing an Editor.
        string output = repository.PathOf("artifacts/console-selection");
        int status = await ValidationCommand.ExecuteAsync([
            "plan",
            "--engine-root",
            repository.PathOf("."),
            "--dotnet",
            repository.dotnet,
            "--base",
            "HEAD",
            "--output",
            output,
            "--backend-store",
            "artifacts/backend-store"
        ]);
        Assert.Equal(0, status);
        Assert.False(File.Exists(Path.Combine(output, "preparation.json")));
        using JsonDocument selection = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "plan.json")));
        string[] owners = selection.RootElement.GetProperty("owners").EnumerateArray().Select(value => value.GetString()!).ToArray();
        Assert.Contains("src/editor/presentation/Inno.Editor.Avalonia/Inno.Editor.Avalonia.csproj", owners);
        Assert.Contains("entry/InnoEngine.Editor/InnoEngine.Editor.csproj", owners);
        Assert.Contains(
            selection.RootElement.GetProperty("checks").EnumerateArray(),
            static check => check.GetProperty("id").GetString() == "editor-products"
        );
        Assert.DoesNotContain("tests/editor/framework/Inno.Editor.Settings.Tests/Inno.Editor.Settings.Tests.csproj", owners);
        Assert.DoesNotContain("tests/build/pipeline/Inno.Build.Tests/Inno.Build.Tests.csproj", owners);
        Assert.DoesNotContain("tests/build/pipeline/Inno.Build.Integration.Tests/Inno.Build.Integration.Tests.csproj", owners);
        Assert.DoesNotContain("tests/services/input/Inno.Input.Tests/Inno.Input.Tests.csproj", owners);
        Assert.False(Directory.Exists(repository.PathOf("artifacts/backend-store")));
    }

    [Fact]
    public async Task SharedTestExecutorSelectsItsBehaviorContractAndRemainsAnExecutionInput()
    {
        using var repository = new ValidationRepository();
        const string EXECUTOR = "tools/Inno.Tooling.Validation/ValidationTestExecution.cs";
        const string UNRELATED = "tests/Unrelated.Tests/Unrelated.Tests.csproj";
        repository.Write(
            UNRELATED,
            ValidationRepository.Project(
                "<PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>contract</InnoValidationLayer></PropertyGroup>"
            )
        );
        repository.Write(EXECUTOR, "// Original executor.");
        const string SUBJECT = "tests/Example.Tests/Example.Tests.csproj";
        repository.Write(
            SUBJECT,
            File.ReadAllText(repository.PathOf(SUBJECT)).Replace(
                "</Project>",
                "<ItemGroup><InnoValidationInput Include=\"../../tools/Inno.Tooling.Validation/ValidationTestExecution.cs\" /></ItemGroup></Project>",
                StringComparison.Ordinal
            )
        );
        repository.Git("add", EXECUTOR, UNRELATED, SUBJECT);
        repository.Git("commit", "-m", "Declare the shared test executor");
        using JsonDocument initial = await repository.PlanAsync();
        string original = initial.RootElement.GetProperty("inputs").GetProperty(EXECUTOR).GetString()!;
        repository.Write(EXECUTOR, "// Changed executor.");
        using JsonDocument changed = await repository.PlanAsync();
        Assert.False(changed.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(changed));
        Assert.DoesNotContain(UNRELATED, Owners(changed));
        Assert.DoesNotContain("src/Other/Other.csproj", Owners(changed));
        Assert.NotEqual(original, changed.RootElement.GetProperty("inputs").GetProperty(EXECUTOR).GetString());
        JsonElement[] checks = changed.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        Assert.All(
            checks.Where(
                check => check.GetProperty("kind").GetString() == "test" && check.GetProperty("exclusion").ValueKind == JsonValueKind.Null
            ),
            test =>
            {
                Assert.Equal(SUBJECT, test.GetProperty("owner").GetString());
                Assert.Contains(EXECUTOR, test.GetProperty("inputs").EnumerateArray().Select(static value => value.GetString()));
            }
        );
        Assert.All(checks.Where(check => check.GetProperty("kind").GetString() == "build"), build =>
            Assert.DoesNotContain(EXECUTOR, build.GetProperty("inputs").EnumerateArray().Select(static value => value.GetString())));
        Assert.DoesNotContain(
            EXECUTOR,
            changed.RootElement.GetProperty("inputSets").GetProperty("tooling").EnumerateArray().Select(static value => value.GetString())
        );
    }

    [Fact]
    public async Task AnotherHostOwnerDoesNotRequestNativePreparationAndUnknownHostsFail()
    {
        using var repository = new ValidationRepository();
        string other = OperatingSystem.IsWindows() ? "macos" : "windows";
        const string OWNER = "tests/Host.Tests/Host.Tests.csproj";
        string definition = ValidationRepository.Project(
            "<PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>native</InnoValidationLayer>"
            + "<InnoValidationEnvironment>" + other + "</InnoValidationEnvironment><InnoTestNativeProduct>editor</InnoTestNativeProduct></PropertyGroup>"
        );
        repository.Write(OWNER, definition);
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Declare native host requirement");
        repository.Write("tests/Host.Tests/Changed.cs", "// Actual host contract input.");
        using (JsonDocument plan = await repository.PlanAsync())
        {
            Assert.False(plan.RootElement.GetProperty("contexts").TryGetProperty("native", out _));
            JsonElement check = plan.RootElement
                .GetProperty("checks")
                .EnumerateArray()
                .Single(item => item.GetProperty("id").GetString() == "test:" + OWNER);
            Assert.Contains("requires OS environment", check.GetProperty("exclusion").GetString());
        }
        string current = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        repository.Write(
            OWNER,
            definition.Replace(
                ">" + other + "</InnoValidationEnvironment>",
                ">" + current + ";unknown</InnoValidationEnvironment>",
                StringComparison.Ordinal
            )
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.PlanAsync());
    }

    [Fact]
    public async Task TrackedContentSelectsConsumersDespitePreservedTimestampAndCachedIndex()
    {
        using var repository = new ValidationRepository();
        const string PATH = "src/Example/Unicode 名称.cs";
        const string ORIGINAL = "namespace Example; public class Changed { public const int Value = 1; }\n";
        repository.Write(PATH, ORIGINAL);
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Track content probe");
        repository.Git("update-index", "--assume-unchanged", PATH);
        string path = repository.PathOf(PATH);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        long length = new FileInfo(path).Length;
        repository.Write(PATH, ORIGINAL.Replace("= 1", "= 2", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, timestamp);
        Assert.Equal(length, new FileInfo(path).Length);
        using JsonDocument plan = await repository.PlanAsync();
        Assert.Contains(PATH, Changes(plan));
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(plan));
    }

    [Fact]
    public async Task StagedChangesRemainSelectedWhenWorktreeMatchesHead()
    {
        using var repository = new ValidationRepository();
        const string PATH = "src/Example/Staged.cs";
        const string ORIGINAL = "namespace Example; public class Staged { public const int Value = 1; }\n";
        repository.Write(PATH, ORIGINAL);
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Track staged probe");
        repository.Write(PATH, ORIGINAL.Replace("= 1", "= 2", StringComparison.Ordinal));
        repository.Git("add", PATH);
        repository.Write(PATH, ORIGINAL);
        using JsonDocument plan = await repository.PlanAsync();
        Assert.Contains(PATH, Changes(plan));
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(plan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitLineEndingConversionDoesNotSelectUnchangedOwners(bool committedCarriageReturns)
    {
        using var repository = new ValidationRepository();
        repository.Git("config", "core.autocrlf", "false");
        if (!committedCarriageReturns)
        {
            repository.Write(".gitattributes", "*.cs text eol=crlf\n");
        }
        repository.Write("src/Example/Unchanged.cs", "namespace Example;\r\npublic class Unchanged { }\r\n");
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Declare checkout line endings");
        repository.Git("config", "core.autocrlf", "true");
        using JsonDocument plan = await repository.PlanAsync();
        Assert.Empty(Changes(plan));
        Assert.Empty(Owners(plan));
    }

    [Fact]
    public async Task HostedRoutingChangesSelectRepositoryChecksWithoutInventingTestProjects()
    {
        using var repository = new ValidationRepository();
        repository.Write(".github/scripts/routing.py", "# Select the hosted matrix\n");
        using JsonDocument plan = await repository.PlanAsync();
        Assert.Empty(Owners(plan));
        Assert.Contains(
            plan.RootElement.GetProperty("checks").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "architecture"
        );
    }

    [Fact]
    public async Task StaticContractRecognitionDoesNotHideAnExplicitProjectConsumer()
    {
        using var repository = new ValidationRepository();
        const string SCRIPT = ".github/scripts/validation.py";
        const string OWNER = "tests/Example.Tests/Example.Tests.csproj";
        repository.Write(SCRIPT, "# Original\n");
        repository.Write(
            OWNER,
            File.ReadAllText(repository.PathOf(OWNER)).Replace(
                "</Project>",
                "<ItemGroup><InnoValidationInput Include=\"../../.github/scripts/validation.py\" /></ItemGroup></Project>",
                StringComparison.Ordinal
            )
        );
        repository.Git("add", SCRIPT, OWNER);
        repository.Git("commit", "-m", "Declare the contract's additional runtime consumer");
        repository.Write(SCRIPT, "# Changed\n");
        using JsonDocument plan = await repository.PlanAsync();
        Assert.False(plan.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains(OWNER, Owners(plan));
        Assert.Contains(
            plan.RootElement.GetProperty("checks").EnumerateArray(),
            check => (
                check.GetProperty("id").GetString() == "build:" + OWNER
                && check.GetProperty("exclusion").ValueKind == JsonValueKind.Null
            )
        );
    }

    [Fact]
    public async Task AddedMovedAndDeletedInputsSelectTheirRealConsumers()
    {
        using var repository = new ValidationRepository();
        repository.Write("src/Example/New.cs", "namespace Example; public sealed class New { }");
        using JsonDocument added = await repository.PlanAsync();
        Assert.Contains("src/Example/New.cs", Changes(added));
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(added));
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Add source");
        File.Move(repository.PathOf("src/Example/New.cs"), repository.PathOf("src/Other/Moved.cs"));
        using JsonDocument moved = await repository.PlanAsync();
        Assert.False(moved.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains("src/Example/New.cs", Changes(moved));
        Assert.Contains("src/Other/Moved.cs", Changes(moved));
        Assert.Contains("src/Example/Example.csproj", Owners(moved));
        Assert.Contains("src/Other/Other.csproj", Owners(moved));
    }

    [Fact]
    public async Task RemovedProjectSelectsSurvivingConsumerFromMergeBase()
    {
        using var repository = new ValidationRepository();
        const string REMOVED = "src/Example/Example.csproj";
        const string CONSUMER = "tests/Example.Tests/Example.Tests.csproj";
        repository.Write(
            CONSUMER,
            File.ReadAllText(repository.PathOf(CONSUMER)).Replace(
                "<ProjectReference Include=",
                "<ProjectReference Condition=\"Exists('../../src/Example/Example.csproj')\" Include=",
                StringComparison.Ordinal
            )
        );
        repository.Git("add", CONSUMER);
        repository.Git("commit", "-m", "Declare optional consumer");
        File.Delete(repository.PathOf(REMOVED));
        using JsonDocument plan = await repository.PlanAsync();
        Assert.False(plan.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains(CONSUMER, Owners(plan));
        Assert.DoesNotContain("src/Other/Other.csproj", Owners(plan));
        Assert.Contains(plan.RootElement.GetProperty("checks").EnumerateArray(), check => (
            check.GetProperty("kind").GetString() == "test" && check.GetProperty("owner").GetString() == CONSUMER
            && check.GetProperty("exclusion").ValueKind == JsonValueKind.Null
        ));
    }

    [Fact]
    public async Task ImportsAndDynamicInputsSelectOwnersWithoutASecondProjectList()
    {
        using var repository = new ValidationRepository();
        repository.Write("Shared.props", "<Project><PropertyGroup><DefineConstants>CHANGED</DefineConstants></PropertyGroup></Project>");
        using JsonDocument imports = await repository.PlanAsync();
        Assert.Contains("src/Example/Example.csproj", Owners(imports));
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Change import");
        repository.Write("fixtures/plugin.txt", "changed dynamic discovery input");
        using JsonDocument dynamicInput = await repository.PlanAsync();
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(dynamicInput));
    }

    [Fact]
    public async Task TestImplementationChangesKeepBehaviorWithoutRecheckingUnchangedProductionApi()
    {
        using var repository = new ValidationRepository();
        repository.Write("tests/Example.Tests/Changed.cs", "namespace Example.Tests; public sealed class Changed { }");
        using JsonDocument tests = await repository.PlanAsync();
        Assert.True(tests.RootElement.GetProperty("portableTestChanges").GetBoolean());
        JsonElement api = Assert.Single(
            tests.RootElement.GetProperty("checks").EnumerateArray().Where(check => check.GetProperty("kind").GetString() == "api")
        );
        Assert.False(string.IsNullOrWhiteSpace(api.GetProperty("exclusion").GetString()));
        Assert.Contains(tests.RootElement.GetProperty("checks").EnumerateArray(), check => (
            check.GetProperty("kind").GetString() == "test"
            && check.GetProperty("exclusion").ValueKind == JsonValueKind.Null
        ));
        repository.Write("src/Example/Changed.cs", "namespace Example; public sealed class Changed { }");
        using JsonDocument production = await repository.PlanAsync();
        Assert.False(production.RootElement.GetProperty("portableTestChanges").GetBoolean());
        api = Assert.Single(
            production.RootElement.GetProperty("checks").EnumerateArray().Where(check => check.GetProperty("kind").GetString() == "api")
        );
        Assert.Equal(JsonValueKind.Null, api.GetProperty("exclusion").ValueKind);
        Assert.Contains(api.GetProperty("projects").EnumerateArray(), project => project.GetString() == "src/Example/Example.csproj");
        Assert.DoesNotContain(
            api.GetProperty("projects").EnumerateArray(),
            project => project.GetString() == "tests/Example.Tests/Example.Tests.csproj"
        );
    }

    [Fact]
    public async Task ReferencePropertyVariantsPreserveConditionalSourceInputsAndNativeRequirements()
    {
        using var repository = new ValidationRepository();
        repository.Write(
            "src/Example/Example.csproj",
            ValidationRepository.Project("""
            <ItemGroup Condition="'$(Flavor)' == 'selected'"><Compile Include="../../fixtures/Selected.cs" /></ItemGroup>
            <PropertyGroup Condition="'$(Flavor)' == 'native'"><InnoProductId>player</InnoProductId></PropertyGroup>
            """)
        );
        repository.Write(
            "tests/Example.Tests/Example.Tests.csproj",
            ValidationRepository.Project("""
            <PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>domain</InnoValidationLayer></PropertyGroup>
            <ItemGroup><ProjectReference Include="../../src/Example/Example.csproj" AdditionalProperties="Flavor=selected" /></ItemGroup>
            """)
        );
        repository.Write("fixtures/Selected.cs", "namespace Example; public sealed class Selected { }");
        repository.Git("add", ".");
        repository.Git("commit", "-m", "Declare conditional reference inputs");
        repository.Write("fixtures/Selected.cs", "namespace Example; public sealed class Selected { public int value; }");
        using JsonDocument plan = await repository.PlanAsync();
        Assert.False(plan.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains("src/Example/Example.csproj", Owners(plan));
        Assert.Contains("tests/Example.Tests/Example.Tests.csproj", Owners(plan));
        string tests = repository.PathOf("tests/Example.Tests/Example.Tests.csproj");
        File.WriteAllText(tests, File.ReadAllText(tests).Replace("Flavor=selected", "Flavor=native", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.PlanAsync());
    }

    [Fact]
    public async Task SolutionTargetsInvalidateCompilationAndExpandSharedAcceptance()
    {
        using var repository = new ValidationRepository();
        repository.Write("Directory.Solution.targets", "<Project />");
        using JsonDocument plan = await repository.PlanAsync();
        Assert.False(plan.RootElement.GetProperty("full").GetBoolean());
        Assert.Contains(
            plan.RootElement.GetProperty("inputSets").GetProperty("tooling").EnumerateArray(),
            input => input.GetString() == "Directory.Solution.targets"
        );
        Assert.Contains(plan.RootElement.GetProperty("checks").EnumerateArray(), check => (
            check.GetProperty("kind").GetString() == "build" && check.GetProperty("exclusion").ValueKind == JsonValueKind.Null
        ));
    }

    [Theory]
    [InlineData(".github/scripts/unknown.py")]
    [InlineData(".agents/check.py")]
    [InlineData("Unimported.props")]
    public async Task UnownedExecutableInputsIdentifyTheirPath(string path)
    {
        using var repository = new ValidationRepository();
        repository.Write(path, path.EndsWith(".props", StringComparison.Ordinal) ? "<Project />" : "print(1)");
        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => repository.PlanAsync());
        Assert.Contains(path, error.Message);
        Assert.Contains("no declared project or workflow owner", error.Message);
    }

    [Fact]
    public async Task EmptyBehaviorSelectionCannotCertifyProductionChanges()
    {
        using var repository = new ValidationRepository();
        repository.Write("src/Other/Other.cs", "namespace Other; public sealed class Other { }");
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.PlanAsync());
    }
}
