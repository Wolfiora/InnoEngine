using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Build.Execution;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

internal sealed class TaskRuntimePackageInputs
{
    private static readonly string[] ASSET_GROUPS =
    [
        "compile", "runtime", "native", "resource", "runtimeTargets",
        "build", "buildMultiTargeting", "buildTransitive", "contentFiles"
    ];

    internal bool Collect(
        ProjectInstance project,
        ISet<string> inputs,
        CancellationToken cancellationToken
    ) {
        var paths = new PathBoundary();
        string assets = project.GetPropertyValue("ProjectAssetsFile");
        if (assets.Length == 0)
        {
            return true;
        }
        assets = Path.GetFullPath(assets, Path.GetDirectoryName(project.FullPath)!);
        if (!File.Exists(assets))
        {
            return false;
        }
        inputs.Add(assets);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(assets));
        JsonElement root = document.RootElement;
        JsonElement targets = root.GetProperty("targets");
        string framework = project.GetPropertyValue("TargetFramework");
        string moniker = project.GetPropertyValue("TargetFrameworkMoniker");
        string runtime = project.GetPropertyValue("RuntimeIdentifier");
        string suffix = runtime.Length == 0 ? string.Empty : "/" + runtime;
        if (!targets.TryGetProperty(framework + suffix, out JsonElement target)
            && !targets.TryGetProperty(moniker + suffix, out target)
        ) {
            return false;
        }
        JsonElement libraries = root.GetProperty("libraries");
        string[] folders = root.GetProperty("packageFolders")
            .EnumerateObject()
            .Select(static folder => folder.Name)
            .ToArray();
        foreach (JsonProperty dependency in target.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dependency.Value.GetProperty("type").GetString() != "package")
            {
                continue;
            }
            JsonElement library = libraries.GetProperty(dependency.Name);
            string relative = library.GetProperty("path").GetString()
                              ?? throw new InvalidDataException("A restored task package has no location.");
            string? directory = folders.Select(folder => paths.Resolve(folder, relative))
                .FirstOrDefault(Directory.Exists);
            if (directory is null)
            {
                throw new DirectoryNotFoundException(
                    $"The task runtime package '{dependency.Name}' is absent from its restored package roots."
                );
            }
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string group in ASSET_GROUPS)
            {
                if (dependency.Value.TryGetProperty(group, out JsonElement entries))
                {
                    foreach (JsonProperty entry in entries.EnumerateObject())
                    {
                        selected.Add(entry.Name);
                    }
                }
            }
            // Analyzer assemblies are selected from the package file inventory by the SDK,
            // rather than represented as a separate target asset group.
            foreach (JsonElement entry in library.GetProperty("files").EnumerateArray())
            {
                string path = entry.GetString()!;
                if (path.StartsWith("analyzers/", StringComparison.Ordinal)
                    && !path.Contains("/vb/", StringComparison.Ordinal)
                    && !path.Contains("/fs/", StringComparison.Ordinal)
                ) {
                    selected.Add(path);
                }
            }
            foreach (string relativeInput in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Path.GetFileName(relativeInput) == "_._")
                {
                    continue;
                }
                string input = paths.Resolve(directory, relativeInput);
                if (!File.Exists(input))
                {
                    throw new FileNotFoundException(
                        $"The restored task runtime input '{dependency.Name}/{relativeInput}' is absent.",
                        input
                    );
                }
                inputs.Add(input);
            }
        }
        return true;
    }
}
