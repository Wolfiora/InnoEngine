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
using Inno.Build.Toolchains;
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
        ProjectInstance entry = graph.EntryPointNodes.Single().ProjectInstance;
        string sdkRoot = entry.GetPropertyValue("MSBuildToolsPath");
        var dependencies = new ManagedBuildProperties(sdkRoot);
        foreach (ProjectItemInstance task in entry.GetItems("InnoBuildTaskInput"))
        {
            dependencies.Declare(
                task.GetMetadataValue("FullPath"),
                task.GetMetadataValue("TaskName"),
                task.GetMetadataValue("Environment")
            );
        }
        ProjectInstance[] instances = graph.ProjectNodes.Select(static node => node.ProjectInstance)
            .OrderBy(static instance => instance.FullPath, paths)
            .ToArray();
        foreach (ProjectInstance instance in instances)
        {
            foreach (string path in instance.ImportPaths.Prepend(instance.FullPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (inputs.Add(path))
                {
                    dependencies.Include(path);
                }
            }
        }
        declarations.Add(dependencies.CaptureEnvironment());
        foreach (ProjectInstance instance in instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
            needsRestore |= !m_taskRuntimePackageInputs.Collect(instance, inputs, cancellationToken);
            // Ownership is forwarded unchanged. Any derived compiler settings are captured below.
            IEnumerable<KeyValuePair<string, string>> propertiesForBuild = instance.GlobalProperties
                .Where(static entry => !entry.Key.Equals("InnoTaskBootstrapOwner", StringComparison.OrdinalIgnoreCase));
            declarations.Add(instance.FullPath + "|globals=" + dependencies.Capture(propertiesForBuild));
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
}
