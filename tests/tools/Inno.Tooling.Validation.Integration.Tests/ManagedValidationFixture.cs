using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Inno.Testing.Source;
using Inno.Testing.Validation;

namespace Inno.Tooling.Validation.Integration.Tests;

internal sealed class ManagedValidationFixture
{
    internal const string TEST = "tests/services/input/Inno.Input.Tests/Inno.Input.Tests.csproj";
    private const string LOGGER = "tests/support/Inno.Testing.Discovery.TestLogger/Inno.Testing.Discovery.TestLogger.csproj";

    private readonly string m_source = TestRepository.GetRoot(typeof(ManagedValidationFixture).Assembly);

    internal static Task<ValidationRepository> CreateAsync() => new ManagedValidationFixture().PrepareAsync();

    internal static void WriteProbeManager(
        ValidationRepository repository,
        string testType
    ) => repository.Write(
        "src/services/input/Inno.Input/ProbeManager.cs",
        $$"""
            namespace Inno.Input;

            /// <summary>
            /// Owns the active probe for this process.
            /// </summary>
            /// <remarks>
            /// <lifetime scope="process" tests="Inno.Input.Tests.{{testType}}"/>
            /// </remarks>
            public sealed class ProbeManager
            {
                private ProbeManager() {}

                /// <summary>
                /// Gets the registered probe.
                /// </summary>
                public static ProbeManager instance { get; } = new();

                /// <summary>
                /// Gets the process that registered the probe.
                /// </summary>
                public int processID { get; } = System.Environment.ProcessId;
            }

            """
    );

    private async Task<ValidationRepository> PrepareAsync()
    {
        var repository = new ValidationRepository(initialize: Initialize);
        try
        {
            string[] projects = Directory.GetFiles(repository.PathOf("."), "*.csproj", SearchOption.AllDirectories);
            await repository.SdkAsync(["sln", "InnoEngine.sln", "add", .. projects.Order(StringComparer.Ordinal)]);
            repository.Git("add", "InnoEngine.sln");
            repository.Git("commit", "-m", "Register the SDK test owners");
            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    private void Initialize(ValidationRepository repository)
    {
        foreach (string path in new[]
        {
            "tools/Inno.Tooling.Validation/ValidationTestExecution.cs",
            LOGGER,
            "tests/support/Inno.Testing.Discovery.TestLogger/DiscoveryLogger.cs",
            "tests/support/Inno.Testing.Discovery.TestLogger/TestProgressLogger.cs"
        }) {
            repository.Write(path, File.ReadAllText(Path.Combine(m_source, path)));
        }
        repository.Write("AGENTS.md", "# Fixture policy passed\n");
        repository.Write("README.md", "# SDK fixture\n");
        XElement rules = XElement.Load(Path.Combine(m_source, "Directory.Build.targets"));
        string[] compilationTargets = ["ApplyInnoCleanReferencePolicy", "UseInnoVerifiedProjectOutputs"];
        repository.Write(
            "Directory.Build.targets",
            new XElement(
                "Project",
                compilationTargets.Select(name =>
                    rules.Elements("Target").Single(target => (string?)target.Attribute("Name") == name))
            ).ToString()
        );
        repository.Write("src/foundation/core/Inno.Core.IO/Inno.Core.IO.csproj", ValidationRepository.Project());
        repository.Write(
            "src/services/input/Inno.Input/Inno.Input.csproj",
            ValidationRepository.Project("""
            <ItemGroup><ProjectReference Include="../../../foundation/core/Inno.Core.IO/Inno.Core.IO.csproj" /></ItemGroup>
            """)
        );
        repository.Write(
            "src/foundation/extensibility/Inno.Extensibility.Catalogs/Inno.Extensibility.Catalogs.csproj",
            ValidationRepository.Project()
        );
        // The repository architecture check requires the two product composition boundaries.
        const string SHELL = "src/composition/shell/Inno.Shell/Inno.Shell.csproj";
        repository.Write(SHELL, ValidationRepository.Project());
        foreach (string host in new[] {
            "src/composition/editor/Inno.Editor.Interactive/Inno.Editor.Interactive.csproj",
            "src/composition/player/Inno.Player.Runtime/Inno.Player.Runtime.csproj"
        }) {
            string shell = Path.GetRelativePath(Path.GetDirectoryName(host)!, SHELL).Replace('\\', '/');
            repository.Write(host, ValidationRepository.Project($"<ItemGroup><ProjectReference Include=\"{shell}\" /></ItemGroup>"));
        }
        repository.Write(
            TEST,
            ValidationRepository.Project("""
            <PropertyGroup><IsTestProject>true</IsTestProject><InnoValidationLayer>domain</InnoValidationLayer></PropertyGroup>
            <ItemGroup>
              <ProjectReference Include="../../../../src/services/input/Inno.Input/Inno.Input.csproj" />
              <ProjectReference Include="../../../support/Inno.Testing.Discovery.TestLogger/Inno.Testing.Discovery.TestLogger.csproj" ReferenceOutputAssembly="false" />
              <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
              <PackageReference Include="xunit" Version="2.6.6" />
              <PackageReference Include="xunit.runner.visualstudio" Version="2.5.6" />
            </ItemGroup>
            """)
        );
    }
}
