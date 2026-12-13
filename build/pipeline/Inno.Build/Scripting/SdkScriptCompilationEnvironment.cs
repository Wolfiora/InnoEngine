using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Scripting.Compiler;

namespace Inno.Build;

/// <summary>
/// Evaluates the authoring project's selected SDK and maps its framework contract into scripting inputs.
/// </summary>
public sealed class SdkScriptCompilationEnvironment : IScriptCompilationEnvironmentProvider
{
    private const string FRAMEWORK_PROPERTIES = "-getProperty:TargetFramework,LangVersion,DefineConstants,NETCoreSdkVersion,NetCoreTargetingPackRoot";
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly DotNetSdkResolver m_dotNetSdkResolver = new();
    private readonly InstalledScriptFramework.Resolver m_installedScriptFrameworkResolver = new();
    private readonly ScriptPackageSnapshot.Reader m_scriptPackageSnapshotReader = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly ProcessDirectoryStore m_directories = new();
    private readonly string m_dotnetHost;
    private readonly string m_projectRoot;
    private readonly SemaphoreSlim m_frameworkGate = new(1, 1);
    private readonly ScriptPackageSnapshotStore m_packageSnapshots;
    private InstalledScriptFramework? m_installedFramework;

    /// <summary>
    /// Creates a host-owned input provider without selecting installed reference packs independently.
    /// </summary>
    /// <param name="dotnetHost">
    /// The .NET host executable selected by the composition root.
    /// </param>
    /// <param name="projectRoot">
    /// The authoring project whose ancestor SDK configuration governs compilation and IDE use.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A host or project location is empty.
    /// </exception>
    public SdkScriptCompilationEnvironment(
        string dotnetHost,
        string projectRoot
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        m_dotnetHost = dotnetHost;
        m_projectRoot = Path.GetFullPath(projectRoot);
        m_packageSnapshots = new ScriptPackageSnapshotStore(Path.Combine(m_projectRoot, "Library", "Scripting", "PackageSnapshots"));
    }

    /// <inheritdoc/>
    public ScriptCompilationInputs Capture(CancellationToken cancellationToken = default)
        => CaptureAsync(cancellationToken).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public async ValueTask<ScriptPackageAssets> RestorePackagesAsync(
        IReadOnlyList<ScriptPackageReference> references,
        string runtimeIdentifier,
        bool refresh = false,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(references);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ScriptPackageReference[] packages = references.OrderBy(static reference => reference.id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static reference => reference.version, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string requests = Path.Combine(m_projectRoot, "Library", "Scripting", "SdkPackages");
        cancellationToken.ThrowIfCancellationRequested();
        string? selection = m_scriptPackageSnapshotReader.ReadSelectionKey(m_dotnetHost, requests, packages, runtimeIdentifier);
        if (selection is null)
        {
            (ScriptPackageAssets assets, _) = await ResolvePackageAssetsAsync(
                packages,
                runtimeIdentifier,
                requests,
                selection: null,
                cancellationToken
            ).ConfigureAwait(false);
            return assets;
        }

        return await m_packageSnapshots.ResolveAsync(
            selection,
            refresh,
            async token =>
            {
                (ScriptPackageAssets assets, ScriptPackageSnapshot? snapshot) = await ResolvePackageAssetsAsync(
                    packages,
                    runtimeIdentifier,
                    requests,
                    selection,
                    token
                ).ConfigureAwait(false);
                return (assets, snapshot!);
            },
            cancellationToken
        ).ConfigureAwait(false);
    }

    private async Task<(ScriptPackageAssets assets, ScriptPackageSnapshot? snapshot)> ResolvePackageAssetsAsync(
        ScriptPackageReference[] references,
        string runtimeIdentifier,
        string requests,
        string? selection,
        CancellationToken cancellationToken
    ) {
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveDirectoryAsync(
            m_dotnetHost,
            m_projectRoot,
            cancellationToken
        ).ConfigureAwait(false);
        using ProcessOwnedDirectory owner = await m_directories.CreateAsync(requests, cancellationToken).ConfigureAwait(false);
        string project = Path.Combine(owner.directory, "Packages.csproj");
        new XDocument(
            new XElement(
                "Project",
                new XElement(
                    "PropertyGroup",
                    new XElement("ImportDirectoryBuildProps", "false"),
                    new XElement("ImportDirectoryBuildTargets", "false"),
                    new XElement("ImportDirectoryPackagesProps", "false")
                ),
                new XElement("Import", new XAttribute("Project", "Sdk.props"), new XAttribute("Sdk", "Microsoft.NET.Sdk")),
                new XElement(
                    "PropertyGroup",
                    new XElement("TargetFramework", "net10.0"),
                    new XElement("RuntimeIdentifier", runtimeIdentifier),
                    new XElement("SelfContained", "false"),
                    new XElement("EnableDefaultItems", "false"),
                    new XElement("WarningsAsErrors", "$(WarningsAsErrors);NU1605;NU1608;NU1701")
                ),
                new XElement(
                    "ItemGroup",
                    references.Select(static reference => new XElement(
                        "PackageReference",
                        new XAttribute("Include", reference.id),
                        new XAttribute("Version", $"[{reference.version}]"),
                        new XAttribute("ExcludeAssets", "build;buildTransitive;buildMultitargeting;analyzers;contentFiles")
                    ))
                ),
                new XElement("Import", new XAttribute("Project", "Sdk.targets"), new XAttribute("Sdk", "Microsoft.NET.Sdk"))
            )
        ).Save(project);
        _ = await RunSdkAsync(
            sdk,
            [
                sdk.cliPath,
                "restore",
                project,
                "--disable-build-servers",
                "-m:1",
                "-nr:false",
                "-v:quiet",
                "-p:ExcludeRestorePackageImports=true"
            ],
            owner.directory,
            cancellationToken
        ).ConfigureAwait(false);
        string output = await RunSdkAsync(
            sdk,
            [
                sdk.cliPath,
                "msbuild",
                project,
                "-nologo",
                "-m:1",
                "-nr:false",
                "-v:quiet",
                "-t:ResolvePackageAssets",
                "-getItem:ResolvedCompileFileDefinitions,RuntimeCopyLocalItems,NativeCopyLocalItems,ResourceCopyLocalItems,RuntimeTargetsCopyLocalItems"
            ],
            owner.directory,
            cancellationToken
        ).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement items = document.RootElement.GetProperty("Items");
        string[] unsupportedAssets = ReadPaths("NativeCopyLocalItems")
            .Concat(ReadPaths("ResourceCopyLocalItems"))
            .Concat(ReadPaths("RuntimeTargetsCopyLocalItems"))
            .Select(Path.GetFileName)
            .ToArray()!;
        if (unsupportedAssets.Length > 0)
        {
            throw new InvalidDataException(
                $"The script package graph for '{runtimeIdentifier}' selects assets that require additional deployment support: "
                + string.Join(", ", unsupportedAssets)
            );
        }
        ScriptPackageAssets assets = m_scriptPackageSnapshotReader.ReadAssets(
            ReadPaths("ResolvedCompileFileDefinitions"),
            ReadPaths("RuntimeCopyLocalItems"),
            cancellationToken
        );
        ScriptPackageSnapshot? snapshot = null;
        if (selection is not null)
        {
            snapshot = m_scriptPackageSnapshotReader.Capture(
                selection,
                sdk,
                Path.Combine(owner.directory, "obj", "project.assets.json"),
                assets,
                cancellationToken
            );
            if (selection != m_scriptPackageSnapshotReader.ReadSelectionKey(m_dotnetHost, requests, references, runtimeIdentifier))
            {
                throw new InvalidOperationException(
                    "Script package settings changed during SDK resolution. Retry with the current settings."
                );
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (assets, snapshot);

        IEnumerable<string> ReadPaths(string itemName)
            => items.GetProperty(itemName)
                .EnumerateArray()
                .Select(static item => item.GetProperty("FullPath").GetString()!);
    }

    private async Task<ScriptCompilationInputs> CaptureAsync(CancellationToken cancellationToken)
    {
        await m_frameworkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string requests = Path.Combine(m_projectRoot, "Library", "Scripting", "SdkInputs");
            string? selection = m_installedScriptFrameworkResolver.ReadSelectionKey(m_dotnetHost, requests);
            string configuration = ReadConfigurationIdentity(requests);
            ScriptCompilationInputs inputs = m_installedFramework is { } installed && installed.IsCurrent(selection)
                                             ? installed.inputs
                                             : await EvaluateFrameworkAsync(requests, selection, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (configuration != ReadConfigurationIdentity(requests))
            {
                throw new IOException("The inherited script Build configuration changed during SDK evaluation.");
            }
            return new ScriptCompilationInputs(inputs.sdkIdentity, inputs.frameworkReferences, inputs.predefinedSymbols, configuration);
        }
        finally
        {
            m_frameworkGate.Release();
        }
    }

    private string ReadConfigurationIdentity(string requests)
    {
        var paths = new SortedSet<string>(m_scriptPackageSnapshotReader.EnumerateConfigurations(requests), StringComparer.Ordinal);
        string? restoreConfig = Environment.GetEnvironmentVariable("RestoreConfigFile");
        if (!string.IsNullOrEmpty(restoreConfig))
        {
            paths.Add(Path.GetFullPath(restoreConfig, requests));
        }
        for (var directory = new DirectoryInfo(requests); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "global.json");
            if (File.Exists(path))
            {
                paths.Add(path);
            }
        }
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        _ = m_installedScriptFrameworkResolver.AppendEnvironment(hash);
        hash.AppendData([0]);
        foreach (string path in paths)
        {
            using FileStream stream = File.OpenRead(path);
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData([0]);
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task<ScriptCompilationInputs> EvaluateFrameworkAsync(
        string requests,
        string? selection,
        CancellationToken cancellationToken
    ) {
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveDirectoryAsync(
            m_dotnetHost,
            m_projectRoot,
            cancellationToken
        ).ConfigureAwait(false);
        using ProcessOwnedDirectory owner = await m_directories.CreateAsync(requests, cancellationToken).ConfigureAwait(false);
        string project = Path.Combine(owner.directory, "Framework.csproj");
        await File.WriteAllTextAsync(project, """
            <Project>
              <PropertyGroup>
                <ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>
                <ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>
              </PropertyGroup>
              <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>14.0</LangVersion>
                <ImplicitUsings>disable</ImplicitUsings>
                <EnableDefaultItems>false</EnableDefaultItems>
              </PropertyGroup>
              <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
              <Target Name="InitializeScriptDefines">
                <PropertyGroup><DefineConstants></DefineConstants></PropertyGroup>
              </Target>
              <Target Name="CaptureScriptFramework" DependsOnTargets="ResolveReferences;InitializeScriptDefines;AddImplicitDefineConstants" />
              <Target Name="CaptureInstalledScriptFramework"
                      Condition="'@(PackageReference)' == '' and '@(PackageDownload)' == ''"
                      DependsOnTargets="CaptureScriptFramework" />
            </Project>
            """, cancellationToken).ConfigureAwait(false);
        ScriptCompilationInputs? installed = await TryCaptureInstalledFrameworkAsync(
            sdk,
            project,
            owner.directory,
            cancellationToken
        ).ConfigureAwait(false);
        if (installed is null)
        {
            return await CaptureRestoredFrameworkAsync(sdk, project, owner.directory, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (selection is not null && selection == m_installedScriptFrameworkResolver.ReadSelectionKey(m_dotnetHost, requests))
        {
            m_installedFramework = m_installedScriptFrameworkResolver.TryCreate(sdk, selection, installed);
        }
        return installed;
    }

    private async Task<ScriptCompilationInputs?> TryCaptureInstalledFrameworkAsync(
        DotNetSdkDescriptor sdk,
        string project,
        string directory,
        CancellationToken cancellationToken
    ) {
        string output;
        try
        {
            output = await RunSdkAsync(
                sdk,
                [
                    sdk.cliPath,
                    "msbuild",
                    project,
                    "-nologo",
                    "-m:1",
                    "-nr:false",
                    "-t:CollectPackageReferences,CollectPackageDownloads,CaptureInstalledScriptFramework",
                    "-p:SkipResolvePackageAssets=true",
                    "-getItem:PackageReference,PackageDownload,ReferencePath",
                    FRAMEWORK_PROPERTIES
                ],
                directory,
                cancellationToken
            ).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // A failed installed-pack probe is not a restore diagnostic.
            // The normal SDK path reports missing packs and other restore requirements.
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement items = document.RootElement.GetProperty("Items");
        if (items.GetProperty("PackageReference").GetArrayLength() != 0
            || items.GetProperty("PackageDownload").GetArrayLength() != 0
        ) {
            return null;
        }
        string[] references = ReadFrameworkPaths(document.RootElement);
        string? packRoot = document.RootElement.GetProperty("Properties")
            .GetProperty("NetCoreTargetingPackRoot")
            .GetString();
        if (references.Length == 0
            || string.IsNullOrEmpty(packRoot)
            || !Path.IsPathFullyQualified(packRoot)
            || references.Any(path => !IsInstalledPackReference(packRoot, path))
        ) {
            return null;
        }
        return ReadFrameworkInputs(sdk, document.RootElement, references);
    }

    private async Task<ScriptCompilationInputs> CaptureRestoredFrameworkAsync(
        DotNetSdkDescriptor sdk,
        string project,
        string directory,
        CancellationToken cancellationToken
    ) {
        _ = await RunSdkAsync(
            sdk,
            [sdk.cliPath, "restore", project, "--disable-build-servers", "-m:1", "-nr:false", "-v:quiet"],
            directory,
            cancellationToken
        ).ConfigureAwait(false);
        string output = await RunSdkAsync(
            sdk,
            [
                sdk.cliPath,
                "msbuild",
                project,
                "-nologo",
                "-m:1",
                "-nr:false",
                "-t:CaptureScriptFramework",
                "-getItem:ReferencePath",
                FRAMEWORK_PROPERTIES
            ],
            directory,
            cancellationToken
        ).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(output);
        return ReadFrameworkInputs(sdk, document.RootElement, ReadFrameworkPaths(document.RootElement));
    }

    private string[] ReadFrameworkPaths(JsonElement result)
        => result.GetProperty("Items")
            .GetProperty("ReferencePath")
            .EnumerateArray()
            .Select(static item => item.GetProperty("FullPath").GetString()!)
            .ToArray();

    private ScriptCompilationInputs ReadFrameworkInputs(
        DotNetSdkDescriptor sdk,
        JsonElement result,
        string[] references
    ) {
        JsonElement properties = result.GetProperty("Properties");
        if (properties.GetProperty("TargetFramework").GetString() != "net10.0"
            || properties.GetProperty("LangVersion").GetString() != "14.0"
            || properties.GetProperty("NETCoreSdkVersion").GetString() != sdk.sdkIdentity
        ) {
            throw new InvalidDataException("SDK scripting evaluation returned an inconsistent framework, language or SDK identity.");
        }
        return new ScriptCompilationInputs(
            sdk.sdkIdentity,
            references,
            properties.GetProperty("DefineConstants").GetString()!.Split(';', StringSplitOptions.RemoveEmptyEntries)
        );
    }

    private async Task<string> RunSdkAsync(
        DotNetSdkDescriptor sdk,
        IReadOnlyList<string> arguments,
        string directory,
        CancellationToken cancellationToken
    ) {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            await m_toolchainEnvironment.RunAsync(
                sdk.hostPath,
                arguments,
                directory,
                m_dotNetSdkEnvironment.Create(sdk.hostPath),
                output,
                errors,
                cancellationToken
            ).ConfigureAwait(false);
            return output.ToString();
        }
        catch (InvalidOperationException failure)
        {
            throw new InvalidOperationException(
                $"Script project evaluation with SDK '{sdk.sdkIdentity}' failed.\n{output}{errors}",
                failure
            );
        }
    }

    private bool IsInstalledPackReference(
        string packRoot,
        string path
    ) {
        string relative = Path.GetRelativePath(packRoot, path);
        return !Path.IsPathRooted(relative)
               && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
               && File.Exists(path);
    }
}
