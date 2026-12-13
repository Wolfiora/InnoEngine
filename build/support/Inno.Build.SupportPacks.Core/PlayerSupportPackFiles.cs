using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.SupportPacks;

/// <summary>
/// Prepares explicit product source and reference inputs for isolated Support Pack publication.
/// </summary>
public sealed class PlayerSupportPackFiles
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    /// <summary>
    /// Copies the selected project's evaluated source closure into isolated template input.
    /// </summary>
    /// <param name="context">
    /// The selected checkout, SDK and preparation lifetime.
    /// </param>
    /// <param name="project">
    /// The explicit product project to evaluate.
    /// </param>
    /// <param name="destination">
    /// The isolated source input directory.
    /// </param>
    /// <param name="environment">
    /// Optional explicitly selected SDK environment.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels evaluation and source preparation.
    /// </param>
    /// <returns>
    /// Completion after all sources have contained, unique publication paths.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// Source paths collide, escape the root, or the closure is empty.
    /// </exception>
    public async Task CopyPlayerSourcesAsync(
        PlayerSupportPackBuildContext context,
        string project,
        string destination,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default
    ) {
        var paths = new PathBoundary();
        string evaluated = await m_toolchainEnvironment.CaptureOutputAsync(
            context.sdk.hostPath,
            [
                context.sdk.cliPath,
                "msbuild",
                project,
                "-getItem:Compile",
                "-p:Configuration=Release",
                "-p:DesignTimeBuild=true",
                "-nodeReuse:false",
                "-nologo"
            ],
            context.engineRoot,
            m_dotNetSdkEnvironment.Create(context.sdk.hostPath, environment),
            cancellationToken
        ).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(evaluated);
        JsonElement sources = document.RootElement.GetProperty("Items").GetProperty("Compile");
        string projectDirectory = Path.GetDirectoryName(project)!;
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement source in sources.EnumerateArray()
            .OrderBy(static source => source.GetProperty("Identity").GetString(), StringComparer.Ordinal)
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            string input = paths.RequireUnlinkedPath(context.engineRoot, source.GetProperty("FullPath").GetString()!);
            string relative = source.TryGetProperty("Link", out JsonElement link)
                              && !string.IsNullOrWhiteSpace(link.GetString())
                              ? link.GetString()!
                              : Path.GetRelativePath(projectDirectory, input);
            string output = paths.Resolve(destination, relative);
            if (!outputs.Add(relative.Replace('\\', '/')))
            {
                throw new InvalidDataException($"Player sources repeat publication path '{relative}'.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(input, output);
        }
        if (outputs.Count == 0)
        {
            throw new InvalidDataException("The Player project declares no publication sources.");
        }
    }

    /// <summary>
    /// Stages the Player link generators from the build's resolved project references and copies its SDK selection.
    /// </summary>
    /// <param name="context">
    /// The selected checkout, SDK and preparation lifetime.
    /// </param>
    /// <param name="project">
    /// The Player project built in the preparation workspace.
    /// </param>
    /// <param name="playerDirectory">
    /// The isolated template input directory.
    /// </param>
    /// <param name="buildProperties">
    /// The MSBuild property arguments used by the Player build.
    /// </param>
    /// <param name="environment">
    /// Optional explicitly selected SDK environment.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels analyzer path evaluation and staging.
    /// </param>
    /// <returns>
    /// Completion after staging the generators and the SDK selection.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// A required built generator is absent.
    /// </exception>
    public async Task CopyCompositionInputsAsync(
        PlayerSupportPackBuildContext context,
        string project,
        string playerDirectory,
        IReadOnlyList<string> buildProperties,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default
    ) {
        string evaluated = await m_toolchainEnvironment.CaptureOutputAsync(
            context.sdk.hostPath,
            [
                context.sdk.cliPath,
                "msbuild",
                project,
                "-t:ResolveProjectReferences",
                "-getItem:Analyzer",
                "-p:DesignTimeBuild=true",
                "-p:BuildProjectReferences=false",
                "-nodeReuse:false",
                "-nologo",
                .. buildProperties
            ],
            context.engineRoot,
            m_dotNetSdkEnvironment.Create(context.sdk.hostPath, environment),
            cancellationToken
        ).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(evaluated);
        string[] analyzers = document.RootElement
            .GetProperty("Items")
            .GetProperty("Analyzer")
            .EnumerateArray()
            .Select(static analyzer => analyzer.GetProperty("FullPath").GetString()!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        string analyzerDirectory = Path.Combine(playerDirectory, "Analyzers");
        Directory.CreateDirectory(analyzerDirectory);
        foreach (string name in new[] { "Inno.Runtime.Generators.dll", "Inno.Core.Serialization.Generators.dll" })
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? analyzer = analyzers.SingleOrDefault(path => Path.GetFileName(path) == name);
            if (!File.Exists(analyzer))
            {
                throw new FileNotFoundException($"Generator '{name}' is absent from the prepared build.", analyzer ?? name);
            }
            File.Copy(analyzer, Path.Combine(analyzerDirectory, name));
        }
        cancellationToken.ThrowIfCancellationRequested();
        string sdkSelection = Path.Combine(context.engineRoot, "global.json");
        File.Copy(sdkSelection, Path.Combine(playerDirectory, "global.json"));
    }

    /// <summary>
    /// Stages current runtime references while excluding the selected executable and project scripts.
    /// </summary>
    /// <param name="buildOutput">
    /// The explicit product compilation output directory.
    /// </param>
    /// <param name="destination">
    /// The isolated compilation reference directory.
    /// </param>
    /// <param name="productAssemblyName">
    /// The selected executable assembly to exclude from references.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The build produced no runtime compilation references.
    /// </exception>
    public static void CopyReferences(
        string buildOutput,
        string destination,
        string productAssemblyName
    ) {
        var paths = new PathBoundary();
        string dependencyFile = Path.Combine(buildOutput, productAssemblyName + ".deps.json");
        if (!File.Exists(dependencyFile))
        {
            throw new InvalidDataException("Player build has no SDK-selected runtime dependency closure.");
        }
        using JsonDocument dependencies = JsonDocument.Parse(File.ReadAllBytes(dependencyFile));
        JsonElement root = dependencies.RootElement;
        string target = root.GetProperty("runtimeTarget").GetProperty("name").GetString()
                        ?? throw new InvalidDataException("Player dependencies have no explicit runtime target.");
        string[] files = root.GetProperty("targets")
            .GetProperty(target)
            .EnumerateObject()
            .Where(static dependency => dependency.Value.TryGetProperty("runtime", out _))
            .SelectMany(static dependency => dependency.Value.GetProperty("runtime")
                .EnumerateObject()
                .Select(static asset => Path.GetFileName(asset.Name)))
            .Where(name => (
                name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(name) != productAssemblyName
            ))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name => paths.Resolve(buildOutput, name))
            .ToArray();
        if (files.Length == 0)
        {
            throw new InvalidDataException("Player build produced no target compilation references.");
        }
        Directory.CreateDirectory(destination);
        foreach (string file in files)
        {
            if (!File.Exists(file))
            {
                throw new InvalidDataException($"Selected Player dependency '{Path.GetFileName(file)}' was not deployed by the SDK.");
            }
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }
}
