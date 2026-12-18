using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Graph;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

internal sealed class TaskRuntimeRequestKey
{
    private readonly TaskRuntimePackageInputs m_taskRuntimePackageInputs = new();

    internal TaskRuntimeRequestSnapshot Capture(
        string project,
        string artifacts,
        IReadOnlyList<string> targets,
        IDictionary properties,
        CancellationToken cancellationToken
    ) {
        Dictionary<string, string> globals = properties.Cast<DictionaryEntry>().ToDictionary(
            static entry => (string)entry.Key,
            static entry => (string)entry.Value!,
            StringComparer.OrdinalIgnoreCase
        );
        using var collection = new ProjectCollection();
        var graph = new ProjectGraph(project, globals, collection);
        bool needsRestore = false;
        StringComparer paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var inputs = new HashSet<string>(paths);
        List<TaskRuntimeRestoreRequest> restoreRequests = [];
        List<string> declarations = [project, artifacts, string.Join(";", targets)];
        // Execution ownership reaches nested tool builds, but is not a compiler input itself.
        // Evaluated source, imports and compiler properties below still capture any derived behavior.
        declarations.AddRange(
            globals.Where(static entry => IsInputProperty(entry.Key))
                .OrderBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static entry => entry.Key + "=" + entry.Value)
        );
        foreach (ProjectGraphNode node in graph.ProjectNodes.OrderBy(static node => node.ProjectInstance.FullPath, paths))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectInstance instance = node.ProjectInstance;
            foreach (ProjectItemInstance item in instance.GetItems("InnoBuildInputRestoreProject"))
            {
                string restoreProject = Path.GetFullPath(item.EvaluatedInclude, Path.GetDirectoryName(instance.FullPath)!);
                var restoreProperties = new Dictionary<string, string>(
                    instance.GlobalProperties,
                    StringComparer.OrdinalIgnoreCase
                );
                string[] removedProperties = item.GetMetadataValue("GlobalPropertiesToRemove")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries);
                foreach (string removedProperty in removedProperties)
                {
                    restoreProperties.Remove(removedProperty);
                }
                foreach (string declaration in item.GetMetadataValue("AdditionalProperties")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries)
                ) {
                    int separator = declaration.IndexOf('=');
                    if (separator <= 0)
                    {
                        throw new ArgumentException("Owned input restore requires name=value properties.");
                    }
                    restoreProperties[declaration[..separator]] = ProjectCollection.Unescape(declaration[(separator + 1)..]);
                }
                restoreRequests.Add(
                    new TaskRuntimeRestoreRequest(
                        restoreProject,
                        new ReadOnlyDictionary<string, string>(restoreProperties),
                        removedProperties
                    )
                );
            }
            inputs.Add(instance.FullPath);
            foreach (string import in instance.ImportPaths)
            {
                inputs.Add(import);
            }
            needsRestore |= !m_taskRuntimePackageInputs.Collect(instance, inputs, cancellationToken);
            declarations.AddRange(
                instance.GlobalProperties.Where(static entry => IsInputProperty(entry.Key))
                    .OrderBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(entry => instance.FullPath + "|" + entry.Key + "=" + entry.Value)
            );
            foreach (string property in new[]
            {
                "TargetFramework",
                "RuntimeIdentifier",
                "NETCoreSdkRuntimeIdentifier",
                "DefineConstants",
                "LangVersion",
                "Nullable",
                "PathMap",
                "NETCoreSdkVersion",
                "MSBuildToolsPath",
                "MSBuildSDKsPath",
                "TreatWarningsAsErrors",
                "Optimize"
            }) {
                declarations.Add(instance.FullPath + "|" + property + "=" + instance.GetPropertyValue(property));
            }
            foreach (ProjectItemInstance item in instance.Items)
            {
                bool source = item.ItemType is "Compile" or "EmbeddedResource" or "Analyzer"
                              or "AdditionalFiles" or "EditorConfigFiles" or "GlobalAnalyzerConfigFiles" or "AdditionalCompileInputs";
                bool copy = item.GetMetadataValue("CopyToOutputDirectory") is "Always" or "PreserveNewest";
                if (source || copy)
                {
                    string input = Path.GetFullPath(item.EvaluatedInclude, Path.GetDirectoryName(instance.FullPath)!);
                    if (File.Exists(input))
                    {
                        inputs.Add(input);
                    }
                }
                if (item.ItemType == "Reference" && item.GetMetadataValue("HintPath") is string hint && hint.Length != 0)
                {
                    string input = Path.GetFullPath(hint, Path.GetDirectoryName(instance.FullPath)!);
                    if (File.Exists(input))
                    {
                        inputs.Add(input);
                    }
                }
                if (item.ItemType == "PackageReference")
                {
                    declarations.Add(instance.FullPath + "|package:" + item.EvaluatedInclude + "=" + item.GetMetadataValue("Version"));
                }
            }
            for (DirectoryInfo? directory = new(
                Path.GetDirectoryName(instance.FullPath)!
            ); directory is not null; directory = directory.Parent
            ) {
                string sdkSelection = Path.Combine(directory.FullName, "global.json");
                if (File.Exists(sdkSelection))
                {
                    inputs.Add(sdkSelection);
                    break;
                }
            }
        }
        string sdkRoot = graph.EntryPointNodes.Single().ProjectInstance.GetPropertyValue("MSBuildToolsPath");
        foreach (string name in new[] { "Microsoft.Build.dll", "Microsoft.Build.Framework.dll", "Microsoft.Build.Utilities.Core.dll",
            "Microsoft.Build.Tasks.Core.dll", "MSBuild.runtimeconfig.json", "MSBuild.deps.json" }
        ) {
            string path = Path.Combine(sdkRoot, name);
            if (File.Exists(path))
            {
                inputs.Add(path);
            }
        }
        string compiler = Path.Combine(sdkRoot, "Roslyn", "bincore");
        if (Directory.Exists(compiler))
        {
            foreach (string path in Directory.EnumerateFiles(compiler))
            {
                inputs.Add(path);
            }
        }
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var revisions = new FileRevisionReader(project);
        var versions = new Dictionary<string, string>(paths);
        foreach (string declaration in declarations)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(declaration + "\n"));
        }
        foreach (string input in inputs.Order(paths))
        {
            cancellationToken.ThrowIfCancellationRequested();
            digest.AppendData(Encoding.UTF8.GetBytes(input + "\n"));
            string version = revisions.Read(input);
            digest.AppendData(Encoding.UTF8.GetBytes(version + "\n"));
            versions.Add(input, version);
        }
        revisions.Verify();
        return new TaskRuntimeRequestSnapshot(
            Convert.ToHexString(digest.GetHashAndReset()),
            needsRestore,
            new ReadOnlyDictionary<string, string>(versions),
            declarations.AsReadOnly(),
            restoreRequests.AsReadOnly()
        );
    }

    private static bool IsInputProperty(string name)
        => !string.Equals(name, "InnoTaskBootstrapOwner", StringComparison.OrdinalIgnoreCase);
}
