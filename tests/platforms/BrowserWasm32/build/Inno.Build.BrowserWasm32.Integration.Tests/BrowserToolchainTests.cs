using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Build.BrowserWasm32;
using Inno.Build.Toolchains;

namespace Inno.Build.BrowserWasm32.Integration.Tests;

public sealed class BrowserToolchainTests : IDisposable
{
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly EmscriptenToolchainResolver m_resolver = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoBrowserToolchainTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public async Task EnvironmentUsesTheProjectSelectedToolsWithoutChangingTheParent()
    {
        string project = CreateProject();
        string? parentCache = Environment.GetEnvironmentVariable("EM_CACHE");
        string? parentRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        string? parentLlvm = Environment.GetEnvironmentVariable("DOTNET_EMSCRIPTEN_LLVM_ROOT");

        IReadOnlyDictionary<string, string> environment = await m_resolver.ResolveAsync("dotnet", project);

        Assert.Equal(Path.Combine(m_root, "selected-sdk", "bin"), environment["DOTNET_EMSCRIPTEN_LLVM_ROOT"]);
        Assert.True(
            File.Exists(Path.Combine(environment["DOTNET_EMSCRIPTEN_LLVM_ROOT"], OperatingSystem.IsWindows() ? "clang.exe" : "clang"))
        );
        Assert.True(
            File.Exists(Path.Combine(environment["DOTNET_EMSCRIPTEN_LLVM_ROOT"], OperatingSystem.IsWindows() ? "clang++.exe" : "clang++"))
        );
        Assert.Equal(Path.Combine(m_root, "selected-cache"), environment["EM_CACHE"]);
        Assert.Equal(Path.Combine(m_root, "selected-node", "bin", NodeFileName()), environment["EMSDK_NODE"]);
        Assert.False(environment.ContainsKey("EMCC_CORES"));
        Assert.False(environment.ContainsKey("BINARYEN_CORES"));
        Assert.Equal(parentCache, Environment.GetEnvironmentVariable("EM_CACHE"));
        Assert.Equal(parentRoot, Environment.GetEnvironmentVariable("DOTNET_ROOT"));
        Assert.Equal(parentLlvm, Environment.GetEnvironmentVariable("DOTNET_EMSCRIPTEN_LLVM_ROOT"));
    }

    [Fact]
    public async Task EnvironmentRejectsAnIncompleteSelectedToolchain()
    {
        string project = CreateProject();
        File.Delete(Path.Combine(m_root, "selected-node", "bin", NodeFileName()));

        FileNotFoundException failure = await Assert.ThrowsAsync<FileNotFoundException>(
            () => m_resolver.ResolveAsync("dotnet", project)
        );

        Assert.EndsWith(NodeFileName(), failure.FileName);
    }

    [Fact]
    public async Task EnvironmentRejectsAProjectWithoutWorkloadSelection()
    {
        Directory.CreateDirectory(m_root);
        string project = Path.Combine(m_root, "NoWorkload.proj");
        new XDocument(new XElement("Project")).Save(project);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => m_resolver.ResolveAsync("dotnet", project)
        );

        Assert.Contains("EmscriptenSdkToolsPath", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CapturePreservesStructuredArgumentsAndChildOnlyEnvironment()
    {
        const string VARIABLE = "INNO_TOOLCHAIN_TEST_VALUE";
        const string VALUE = "spaces and `literal` $characters";
        string? parent = Environment.GetEnvironmentVariable(VARIABLE);
        Directory.CreateDirectory(m_root);
        string project = Path.Combine(m_root, "Environment.proj");
        new XDocument(
            new XElement("Project", new XElement("PropertyGroup", new XElement("Result", "$(" + VARIABLE + ")")))
        ).Save(project);

        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            "dotnet",
            ["msbuild", project, "-nologo", "-nodeReuse:false", "-getProperty:Result"],
            m_root,
            new Dictionary<string, string?> { [VARIABLE] = VALUE },
            CancellationToken.None
        );

        Assert.Equal(VALUE, output.Trim());
        Assert.Equal(parent, Environment.GetEnvironmentVariable(VARIABLE));
    }

    [Fact]
    public async Task CaptureRejectsFailedTools()
    {
        Directory.CreateDirectory(m_root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => m_toolchainEnvironment.CaptureOutputAsync(
            "dotnet",
            ["--inno-invalid-option"],
            m_root,
            cancellationToken: CancellationToken.None
        ));
    }

    [Fact]
    public async Task CaptureDoesNotStartAnAlreadyCanceledOperation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m_toolchainEnvironment.CaptureOutputAsync(
            "inno-tool-that-does-not-exist",
            [],
            m_root,
            cancellationToken: cancellation.Token
        ));
    }

    private string CreateProject()
    {
        string sdk = Path.Combine(m_root, "selected-sdk");
        string node = Path.Combine(m_root, "selected-node");
        string python = Path.Combine(m_root, "selected-python");
        string cache = Path.Combine(m_root, "selected-cache");
        Directory.CreateDirectory(Path.Combine(sdk, "bin"));
        File.WriteAllText(Path.Combine(sdk, "bin", OperatingSystem.IsWindows() ? "clang.exe" : "clang"), string.Empty);
        File.WriteAllText(Path.Combine(sdk, "bin", OperatingSystem.IsWindows() ? "clang++.exe" : "clang++"), string.Empty);
        Directory.CreateDirectory(Path.Combine(node, "bin"));
        Directory.CreateDirectory(python);
        Directory.CreateDirectory(Path.Combine(cache, "sysroot"));
        File.WriteAllText(Path.Combine(node, "bin", NodeFileName()), string.Empty);
        File.WriteAllText(Path.Combine(python, "python.exe"), string.Empty);
        string project = Path.Combine(m_root, "SelectedWorkload.proj");
        new XDocument(
            new XElement(
                "Project",
                new XElement(
                    "PropertyGroup",
                    new XElement("EmscriptenSdkToolsPath", sdk),
                    new XElement("EmscriptenNodeToolsPath", node),
                    new XElement("EmscriptenPythonToolsPath", python),
                    new XElement("EmscriptenCacheSdkCacheDir", cache)
                )
            )
        ).Save(project);
        return project;
    }

    private static string NodeFileName() => OperatingSystem.IsWindows() ? "node.exe" : "node";
}
