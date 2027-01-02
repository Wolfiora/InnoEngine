using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using BGCS.Configuration;
using BGCS.Core;
using Xunit;
using Inno.Build.Bindings;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Bindings.Integration.Tests;

public sealed class NativeBindingGenerationTests : IDisposable
{
    private readonly BindingTestProfile m_profile = new("fixture-target");
    private readonly NativeArtifactPublisher m_nativeArtifactPublisher = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();

    private readonly string m_root = Path.Combine(
        new PhysicalPathResolver().Resolve(Path.GetTempPath()),
        "InnoNativeBindingTests",
        Guid.NewGuid().ToString("N")
    );

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task DependencyPackageRetainsBindingsWithoutConsumerGeneration()
    {
        CreateConfig("int sample(int value);");
        string inputs = Path.Combine(m_root, "Bindings");
        Directory.CreateDirectory(inputs);
        File.Move(Path.Combine(m_root, "bindings.props"), Path.Combine(inputs, "bindings.props"));
        File.Move(Path.Combine(m_root, "bindgen.json"), Path.Combine(inputs, "bindgen.json"));
        string config = Path.Combine(inputs, "bindgen.json");
        File.WriteAllText(config, """
            {"schemaVersion":2,"library":{"id":"fixture","nativeName":"fixture"},
             "source":{"language":"c","headers":["../Source/api.h"],"includeDirectories":["../Source"]},
             "api":{"namespace":"Fixture.Native","name":"Api","importMode":"functionTable"},
             "output":{"root":"Generated","layout":"singleFile"}}
            """);
        var catalog = new NativeBindingCatalog("fixture-target", "windows-x64-msvc", "dotnet.coreclr", "Fixture.csproj", false);
        var owner = new NativeComponentDescriptor(
            "fixture",
            "Fixture.csproj",
            "Fixture.csproj",
            bindingDefinition: "Bindings/bindings.props"
        );
        string generator = Path.Combine(m_root, "build/bindings/Inno.Build.Bindings");
        Directory.CreateDirectory(generator);
        File.WriteAllText(Path.Combine(generator, "Inno.Build.Bindings.csproj"), "<Project />");
        Directory.CreateDirectory(Path.Combine(m_root, "build/msbuild"));
        File.WriteAllText(
            Path.Combine(m_root, "build/msbuild/Inno.Packages.props"),
            "<Project><InnoBgcsPackageVersion>1</InnoBgcsPackageVersion></Project>"
        );
        var initial = new NativeBuildContext(m_root, "release");
        using (NativeBindingGenerationResult generated = await m_profile.CreateGenerator().GenerateAsync(
            initial,
            new NativeBindingGenerationRequest([owner], "fixture-target"),
            CancellationToken.None
        )) {
            using var publication = new BindingSourcePublication(m_root);
            publication.Capture(initial, new NativeBindingGenerationRequest([owner], "fixture-target"));
            publication.Stage(
                initial,
                catalog,
                owner,
                new NativeComponentBuildOptions(NativeLibraryKind.Shared),
                generated[owner.nativeProject],
                CancellationToken.None
            );
            await publication.CommitAsync(CancellationToken.None);
        }
        string staged = Path.Combine(m_root, "Generated", "fixture-target");
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(staged, "binding.json")));
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(staged, "Managed", "Bindings.cs")));
        NativeBindingCompilation published = NativeBindingCompilation.Load(Path.Combine(staged, "Native"));
        Assert.All(published.files, file => Assert.Contains(published.roots, root => root.id == file.rootId && root.frozen));
        File.WriteAllText(Path.Combine(m_root, ".gitignore"), "artifacts/\nobj/\nconsumer/\n");
        await GitAsync(m_root, "init");
        await GitAsync(m_root, "add", ".");
        await GitAsync(m_root, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-m", "Binding source");
        string consumer = Path.Combine(m_root, "consumer");
        await GitAsync(m_root, "clone", "--no-hardlinks", m_root, consumer);
        NativeComponentDescriptor component = owner;
        string sdk = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        var tools = new NativeToolchainSelection(
            "fixture-target",
            new BuildHostDescriptor("fixture-host", "fixture-arch"),
            new Dictionary<string, string> { ["sdk"] = sdk },
            new Dictionary<string, string>(),
            [],
            [],
            new NativeLinkPlan(sharedLibraryExtension: ".data"),
            false
        );
        NativeBuildContext context = new NativeBuildContext(m_root, "release").WithToolchain(tools)
            .WithBindingCatalog(catalog);
        int productions = 0;
        NativeBuildRecipe Recipe(NativeBuildContext current)
            => new(
                component,
                "fixture",
                "fixture-target",
                [NativeBuildInput.FromPath(current.engineRoot, Path.Combine(current.engineRoot, "Source"))],
                ["fixture"]
            );
        var plan = new ProductNativeBuildPlan("fixture", [new ProductNativeBuildStep(
            "fixture",
            component,
            new NativeComponentBuildOptions(NativeLibraryKind.Shared),
            [],
            (
                current,
                _,
                cancellation
            ) => m_nativeArtifactPublisher.PublishAsync(
                current,
                Recipe(current),
                (
                    _,
                    output,
                    token
                ) =>
                {
                    productions++;
                    return File.WriteAllTextAsync(Path.Combine(output, "fixture.data"), "native payload", token);
                },
                describeOutputs: static (
                    _,
                    output
                ) =>
                    [new NativeArtifact("fixture", Path.Combine(output, "fixture.data"), NativeArtifactRole.SharedLibrary)],
                cancellationToken: cancellation
            ),
            Recipe,
            static (
                relative,
                _
            ) => relative
        )]);
        using ProductNativeBuildResult produced = await new ComponentNativeProductExecutor().BuildAsync(
            context,
            plan,
            CancellationToken.None
        );
        string selection = await m_nativeDependencyManifest.ExportAsync(
            context,
            plan,
            produced,
            Path.Combine(m_root, "artifacts", "export")
        );
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(selection));
        JsonElement asset = manifest.RootElement.GetProperty("assets")[0];
        string downloads = Path.Combine(consumer, "artifacts", "fixture-target", "native");
        Directory.CreateDirectory(downloads);
        File.Copy(
            Path.Combine(m_root, "artifacts", "export", asset.GetProperty("asset").GetString()!),
            Path.Combine(downloads, asset.GetProperty("sha256").GetString() + ".zip")
        );
        string selected = Path.Combine(consumer, "artifacts", "selection.json");
        File.Copy(selection, selected);
        string managed = File.ReadAllText(produced[0].bindingGeneration!.bindingsPath);
        using (ProductNativeBuildResult imported = await m_nativeDependencyManifest.AcquireAsync(
            consumer,
            selected,
            "fixture-target",
            "release",
            plan
        )) {
            NativeBindingGenerationDescriptor binding = imported.bindingGenerations[component.nativeProject];
            Assert.Equal(produced[0].bindingGeneration!.fingerprint, binding.fingerprint);
            Assert.Equal(managed, File.ReadAllText(binding.bindingsPath));
            Assert.StartsWith(consumer + Path.DirectorySeparatorChar, binding.bindingsPath);
            Assert.Equal(binding, imported[0].bindingGeneration);
            Assert.NotEmpty(NativeBindingCompilation.Load(binding.nativeDirectory).roots);
            Assert.Equal(1, productions);
        }
        using ProductNativeBuildResult warm = await m_nativeDependencyManifest.AcquireAsync(
            consumer,
            selected,
            "fixture-target",
            "release",
            plan
        );
        Assert.Equal(managed, File.ReadAllText(warm[0].bindingGeneration!.bindingsPath));
        Assert.Equal(1, productions);

        static Task<string> GitAsync(
            string root,
            params string[] arguments
        ) => new ToolchainEnvironment().CaptureOutputAsync("git", arguments, root, cancellationToken: CancellationToken.None);
    }

    [Theory]
    [InlineData(NativeLibraryKind.Static, false)]
    [InlineData(NativeLibraryKind.Shared, true)]
    public void ManagedSelectionPreservesImportInitializationIndependentlyOfLinkage(
        NativeLibraryKind linkage,
        bool runtimeImports
    ) {
        string output = Path.Combine(m_root, "ImportSelection.props");
        var generations = new Dictionary<string, NativeBindingGenerationDescriptor>
        {
            ["Inno.Native.Text.csproj"] = SelectedGeneration("selected", runtimeImports)
        };
        var links = new Dictionary<string, NativeLibraryKind> { ["Inno.Native.Text.csproj"] = linkage };
        NativeBindingGenerationDescriptor.WriteSelection(output, generations, links);
        XElement group = XDocument.Load(output).Root!.Element("PropertyGroup")!;
        Assert.Equal(runtimeImports ? "true" : "false", group.Element("InnoNativeRuntimeImports")!.Value);
        Assert.Equal(linkage.ToString(), group.Element("InnoNativeLibraryKind")!.Value);
        NativeBindingGenerationDescriptor.ValidateSelection(output, generations, links);
        Assert.Throws<InvalidDataException>(() => NativeBindingGenerationDescriptor.ValidateSelection(
            output,
            new Dictionary<string, NativeBindingGenerationDescriptor>
            {
                ["Inno.Native.Text.csproj"] = SelectedGeneration("selected", !runtimeImports)
            },
            links
        ));
    }

    [Fact]
    public void PublicationRejectsChangedOrIncompleteManagedSelection()
    {
        string output = Path.Combine(m_root, "BindingSelection.props");
        var original = new Dictionary<string, NativeBindingGenerationDescriptor>
        {
            ["Inno.Native.Text.csproj"] = SelectedGeneration("original")
        };
        var linkage = new Dictionary<string, NativeLibraryKind>
        {
            ["Inno.Native.Text.csproj"] = NativeLibraryKind.Shared
        };
        NativeBindingGenerationDescriptor.WriteSelection(output, original, linkage);
        NativeBindingGenerationDescriptor.ValidateSelection(output, original, linkage);
        Assert.Throws<InvalidDataException>(() => NativeBindingGenerationDescriptor.ValidateSelection(
            output,
            new Dictionary<string, NativeBindingGenerationDescriptor>
            {
                ["Inno.Native.Text.csproj"] = SelectedGeneration("changed")
            },
            linkage
        ));
        Assert.Throws<InvalidDataException>(() => NativeBindingGenerationDescriptor.ValidateSelection(
            output,
            new Dictionary<string, NativeBindingGenerationDescriptor>(),
            new Dictionary<string, NativeLibraryKind>()
        ));
        Assert.Throws<InvalidDataException>(() => NativeBindingGenerationDescriptor.ValidateSelection(
            output,
            original,
            new Dictionary<string, NativeLibraryKind> { ["Inno.Native.Text.csproj"] = NativeLibraryKind.Static }
        ));
        Assert.Throws<ArgumentException>(() => NativeBindingGenerationDescriptor.WriteSelection(
            output,
            original,
            new Dictionary<string, NativeLibraryKind>()
        ));
        Assert.Equal(
            "original",
            XDocument.Load(output).Root!.Element("PropertyGroup")!
                .Element("BindGenExpectedFingerprint")!.Value
        );
    }

    [Fact]
    public void CollidingManagedSelectionDoesNotReplaceAnExistingCompleteSelection()
    {
        string output = Path.Combine(m_root, "BindingSelection.props");
        Directory.CreateDirectory(Path.Combine(m_root, "Source"));
        File.WriteAllText(output, "previous complete selection");

        Assert.Throws<ArgumentException>(() => NativeBindingGenerationDescriptor.WriteSelection(
            output,
            new Dictionary<string, NativeBindingGenerationDescriptor>
            {
                ["first/Inno.Native.Text.csproj"] = SelectedGeneration("first"),
                ["second/inno.native.text.csproj"] = SelectedGeneration("second")
            },
            new Dictionary<string, NativeLibraryKind>
            {
                ["first/Inno.Native.Text.csproj"] = NativeLibraryKind.Shared,
                ["second/inno.native.text.csproj"] = NativeLibraryKind.Shared
            }
        ));
        Assert.Equal("previous complete selection", File.ReadAllText(output));
    }

    [Fact]
    public void UnsafeManagedProjectNameIsRejectedBeforeCreatingSelectionOutput()
    {
        string output = Path.Combine(m_root, "BindingSelection.props");
        Assert.Throws<ArgumentException>(() => NativeBindingGenerationDescriptor.WriteSelection(
            output,
            new Dictionary<string, NativeBindingGenerationDescriptor>
            {
                ["Inno'Injected.csproj"] = SelectedGeneration("selected")
            },
            new Dictionary<string, NativeLibraryKind> { ["Inno'Injected.csproj"] = NativeLibraryKind.Shared }
        ));
        Assert.False(Directory.Exists(m_root));
    }

    [Theory]
    [InlineData(BindingImportMode.LibraryImport)]
    [InlineData(BindingImportMode.DllImport)]
    [Trait("ExternalDependency", "BGCS")]
    public async Task PlatformImportChoiceChangesOfficialGenerationAndFrozenSelection(BindingImportMode importMode)
    {
        CreateConfig("unsigned long long sample(void* value);");
        NativeBindingGenerationDescriptor provider = await GenerateAsync();
        var component = new NativeComponentDescriptor(
            "fixture",
            "Fixture.csproj",
            "Fixture.csproj",
            bindingDefinition: "bindings.props"
        );
        var request = new NativeBindingGenerationRequest([component], "fixture-target");
        var profile = new NativeBindingProfile(
            "fixture-target",
            new TargetConfiguration { id = "windows-x64-msvc" },
            importMode: importMode
        );
        using NativeBindingGenerationResult result = await new NativeBindingGenerator(profile).GenerateAsync(
            new NativeBuildContext(m_root, "release"),
            request,
            CancellationToken.None
        );
        NativeBindingGenerationDescriptor imports = result[component.nativeProject];
        Assert.False(provider.usesRuntimeImports);
        Assert.True(imports.usesRuntimeImports);
        Assert.NotEqual(provider.fingerprint, imports.fingerprint);
        string source = File.ReadAllText(imports.bindingsPath);
        Assert.Contains(importMode + "(", source);
        Assert.DoesNotContain("delegate* unmanaged", source);
    }

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task SourceChangesSelectIndependentGenerationsAndTamperingIsRepaired()
    {
        CreateConfig("int sample(int value);");
        NativeBindingGenerationDescriptor first = await GenerateAsync();
        string original = File.ReadAllText(first.bindingsPath);
        Assert.Contains(Path.Combine(first.fingerprint, "Generated", "Bindings.cs"), first.bindingsPath);
        string descriptorPath = Path.Combine(m_root, "requests", "descriptor.json");
        first.Write(descriptorPath);
        Assert.Equal(first.bindingsPath, NativeBindingGenerationDescriptor.Load(descriptorPath).bindingsPath);
        Assert.True(
            BuildArtifactManifest.IsComplete(
                Path.GetDirectoryName(Path.GetDirectoryName(first.bindingsPath))!,
                first.fingerprint,
                ["Native", "Generated"]
            )
        );

        File.WriteAllText(first.bindingsPath, "tampered");
        NativeBindingGenerationDescriptor repaired = await GenerateAsync();
        Assert.Equal(first.fingerprint, repaired.fingerprint);
        Assert.Equal(original, File.ReadAllText(repaired.bindingsPath));

        File.WriteAllText(Path.Combine(m_root, "Source", "api.h"), "long long sample(long long value);");
        await Assert.ThrowsAsync<InvalidOperationException>(() => GenerateAsync(expected: first.fingerprint));
        NativeBindingGenerationDescriptor changed = await GenerateAsync();
        Assert.NotEqual(first.fingerprint, changed.fingerprint);
        Assert.Equal(original, File.ReadAllText(first.bindingsPath));
        Assert.NotEqual(original, File.ReadAllText(changed.bindingsPath));
    }

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task CppBridgeAndManagedBindingsShareOneCompletedGeneration()
    {
        string config = CreateConfig("int sample(int value);");
        string facade = Path.Combine(m_root, "Source", "facade.hpp");
        File.WriteAllText(
            facade,
            "class Counter { public: explicit Counter(int value) : value_(value) {} int Add(int value) { return value_ + value; } private: int value_; };"
        );
        WriteCppConfig(config);
        NativeBindingGenerationDescriptor first = await GenerateAsync();
        NativeBindingCompilation compilation = NativeBindingCompilation.Load(first.nativeDirectory);
        Assert.Contains(compilation.files, file => file.compile && file.rootId == "generated");
        Assert.Contains(
            compilation.files,
            file => !file.compile && file.rootId == "generated" && file.relativePath.EndsWith(".h", StringComparison.Ordinal)
        );
        Assert.Equal(
            Path.GetDirectoryName(first.nativeDirectory),
            Path.GetDirectoryName(Path.GetDirectoryName(first.bindingsPath))
        );
        Assert.False(Directory.Exists(Path.Combine(m_root, "declared")));
        string original = File.ReadAllText(first.bindingsPath);
        File.WriteAllText(facade, "class Counter { invalid C++; };");
        await Assert.ThrowsAnyAsync<Exception>(() => GenerateAsync());
        Assert.Equal(original, File.ReadAllText(first.bindingsPath));
        Assert.Single(Directory.GetDirectories(Path.Combine(m_root, "artifacts", "bindings", "fixture", "fixture-target")));
    }

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task MaintenanceFailurePreservesBothPublishedOutputTrees()
    {
        string config = CreateConfig("int sample(int value);");
        string facade = Path.Combine(m_root, "Source", "facade.hpp");
        File.WriteAllText(facade, "class Counter { public: int Value() { return 7; } };");
        WriteCppConfig(config);
        NativeBindingGenerationDescriptor initial = await GenerateAsync();
        string source = File.ReadAllText(initial.bindingsPath);
        NativeBindingCompilation compilation = NativeBindingCompilation.Load(initial.nativeDirectory);
        string nativeHeader = Path.Combine(
            initial.nativeDirectory,
            compilation.files.First(file => (
                file.rootId == "generated" && file.relativePath.EndsWith(".h", StringComparison.Ordinal)
            )).relativePath
        );
        string header = File.ReadAllText(nativeHeader);
        string nativeSource = Path.Combine(
            initial.nativeDirectory,
            compilation.files.First(file => (file.rootId == "generated" && file.compile)).relativePath
        );
        string implementation = File.ReadAllText(nativeSource);
        File.WriteAllText(facade, "class Counter { public: int Changed() { return 9; } };");
        File.WriteAllText(config, File.ReadAllText(config).Replace("facade.hpp", "missing.hpp", StringComparison.Ordinal));

        await Assert.ThrowsAnyAsync<Exception>(() => GenerateAsync());

        Assert.Equal(source, File.ReadAllText(initial.bindingsPath));
        Assert.Equal(header, File.ReadAllText(nativeHeader));
        Assert.Equal(implementation, File.ReadAllText(nativeSource));
        Assert.Empty(Directory.GetDirectories(m_root, ".bgcs-staging-*", SearchOption.AllDirectories));
    }

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task FailedOrCanceledGenerationKeepsTheLastCompleteBundle()
    {
        CreateConfig("int sample(int value);");
        NativeBindingGenerationDescriptor first = await GenerateAsync();
        string original = File.ReadAllText(first.bindingsPath);
        File.WriteAllText(Path.Combine(m_root, "Source", "api.h"), "this is not valid C;");
        await Assert.ThrowsAnyAsync<Exception>(() => GenerateAsync());
        Assert.Equal(original, File.ReadAllText(first.bindingsPath));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GenerateAsync(cancellationToken: cancellation.Token));
        Assert.Equal(original, File.ReadAllText(first.bindingsPath));
        Assert.Single(Directory.GetDirectories(Path.Combine(m_root, "artifacts", "bindings", "fixture", "fixture-target")));
    }

    [Fact]
    [Trait("ExternalDependency", "BGCS")]
    public async Task CheckOnlyDetectsModifiedOutputsWithoutPublishing()
    {
        CreateConfig("int sample(int value);");
        NativeBindingGenerationDescriptor first = await GenerateAsync();
        await GenerateAsync(checkOnly: true);
        File.WriteAllText(first.bindingsPath, "tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => GenerateAsync(checkOnly: true));
        Assert.Equal("tampered", File.ReadAllText(first.bindingsPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            foreach (string file in Directory.EnumerateFiles(m_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(m_root, recursive: true);
        }
    }

    private string CreateConfig(string header)
    {
        Directory.CreateDirectory(Path.Combine(m_root, "Source"));
        File.WriteAllText(Path.Combine(m_root, "Source", "api.h"), header);
        File.WriteAllText(Path.Combine(m_root, "InnoEngine.sln"), string.Empty);
        File.WriteAllText(Path.Combine(m_root, "Fixture.csproj"), "<Project />");
        WriteDefinition();
        string config = Path.Combine(m_root, "bindgen.json");
        File.WriteAllText(
            config,
            JsonSerializer.Serialize(new
            {
                schemaVersion = 2,
                library = new { id = "fixture", nativeName = "fixture" },
                source = new { language = "c", headers = new[] { "Source/api.h" } },
                api = new { @namespace = "Fixture.Native", name = "Api" },
                output = new { root = "Generated", layout = "singleFile" }
            })
        );
        return config;
    }

    private async Task<NativeBindingGenerationDescriptor> GenerateAsync(
        bool checkOnly = false,
        string? expected = null,
        CancellationToken cancellationToken = default
    ) {
        var owner = new NativeComponentDescriptor(
            "fixture",
            "Fixture.csproj",
            "Fixture.csproj",
            bindingDefinition: "bindings.props"
        );
        Dictionary<string, string>? fingerprints = expected is null
                                                   ? null
                                                   : new Dictionary<string, string> { [owner.nativeProject] = expected };
        var request = new NativeBindingGenerationRequest([owner], "fixture-target", checkOnly, fingerprints);
        using NativeBindingGenerationResult result = await m_profile.CreateGenerator().GenerateAsync(
            new NativeBuildContext(m_root, "release"),
            request,
            cancellationToken
        );
        return result[owner.nativeProject];
    }

    private void WriteDefinition()
        => new XDocument(
            new XElement(
                "Project",
                new XElement(
                    "PropertyGroup",
                    new XElement("InnoNativeComponentId", "fixture"),
                    new XElement("InnoBindingConfig", "bindgen.json")
                )
            )
        )
            .Save(Path.Combine(m_root, "bindings.props"));

    private static NativeBindingGenerationDescriptor SelectedGeneration(
        string fingerprint,
        bool usesRuntimeImports = false
    ) => new()
    {
        fingerprint = fingerprint,
        artifactDirectory = Path.Combine(Path.GetTempPath(), "SelectedGeneration", fingerprint),
        artifactOwnerDirectory = Path.Combine(Path.GetTempPath(), "SelectedGeneration"),
        bindingsPath = Path.Combine(Path.GetTempPath(), "SelectedGeneration", fingerprint, "Generated", "Bindings.cs"),
        usesRuntimeImports = usesRuntimeImports,
        nativeDirectory = string.Empty
    };

    private static void WriteCppConfig(string path)
        => File.WriteAllText(
            path,
            JsonSerializer.Serialize(new
            {
                schemaVersion = 2,
                library = new { id = "fixture", nativeName = "fixture" },
                source = new { language = "cpp", languageStandard = "c++20", headers = new[] { "Source/facade.hpp" } },
                api = new { @namespace = "Fixture.Native", name = "Api" },
                output = new { root = "Generated", layout = "singleFile" }
            })
        );
}
