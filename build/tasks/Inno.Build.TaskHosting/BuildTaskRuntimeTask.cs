using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

/// <summary>
/// Coordinates shared task-runtime compilation before immutable publication and private loading.
/// </summary>
public sealed class BuildTaskRuntimeTask : Task, ICancelableTask
{
    private readonly TaskRuntimePreparation m_taskRuntimePreparation = new();
    private readonly TaskRuntimeRequestKey m_taskRuntimeRequestKey = new();
    private readonly PathBoundary m_paths = new();
    private readonly object m_cancellationGate = new();
    private readonly CancellationTokenSource m_cancellation = new();
    private bool m_finished;

    /// <summary>
    /// Gets or sets the task project whose complete runtime is built by the calling MSBuild engine.
    /// </summary>
    [Required]
    public string ProjectFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the absolute shared intermediate owner, also supplied as ArtifactsPath.
    /// </summary>
    [Required]
    public string ArtifactsDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the private reader location registered before returning an immutable runtime.
    /// </summary>
    [Required]
    public string LoadDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the ordered targets returning the complete hashed runtime closure.
    /// </summary>
    [Required]
    public string[] Targets { get; set; } = [];

    /// <summary>
    /// Gets or sets explicit name=value properties after product-specific global properties are removed.
    /// Explicit values override removal of inherited properties with the same name.
    /// ArtifactsPath is owned by this task and cannot be overridden.
    /// Restore excludes package imports; compilation includes the restored imports in a distinct evaluation.
    /// </summary>
    public string[] Properties { get; set; } = [];

    /// <summary>
    /// Gets or sets parent global properties that must not enter the host tool build.
    /// </summary>
    public string[] RemoveProperties { get; set; } = [];

    /// <summary>
    /// Gets the returned runtime files and their hash metadata after successful compilation.
    /// </summary>
    [Output]
    public ITaskItem[] TargetOutputs { get; private set; } = [];

    /// <summary>
    /// Serializes shared writes across processes while yielding the MSBuild node during ownership waits.
    /// </summary>
    /// <returns>
    /// True after a complete build; false with a logged error after failure or cancellation.
    /// </returns>
    public override bool Execute()
    {
        FileLease[] ownerUses = [];
        try
        {
            CancellationToken token = m_cancellation.Token;
            token.ThrowIfCancellationRequested();
            if (BuildEngine is not IBuildEngine4 engine)
            {
                throw new InvalidOperationException("Task-runtime preparation requires the MSBuild Build-lifetime registry.");
            }
            var scope = new TaskRuntimeBuildScope(engine);
            string project = RequireAbsolute(ProjectFile);
            string artifacts = RequireAbsolute(ArtifactsDirectory);
            string load = RequireAbsolute(LoadDirectory);
            string taskRoot = Path.GetDirectoryName(Path.GetDirectoryName(load))!;
            string cache = Path.Combine(Path.GetDirectoryName(taskRoot)!, "hosts");
            m_paths.RequireUnlinkedPath(taskRoot, load);
            string[] targets = Targets.ToArray();
            string[] removed = RemoveProperties.ToArray();
            if (!File.Exists(project) || targets.Length == 0 || targets.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException("A task project and nonempty build targets are required.");
            }
            IDictionary properties = FreezeProperties(artifacts, removed);
            // MSBuild's API applies undefinitions to the final request. Explicit task
            // properties must survive removal of identically named parent globals.
            removed = removed.Where(name => !properties.Contains(name)).ToArray();
            var workspaces = new BuildCachePublisher(
                Path.GetDirectoryName(artifacts)!,
                BuildCacheArtifactRole.ReusableWorkspace
            );
            ownerUses = AcquireOwnerUses(
                [
                    new BuildCachePublisher(cache, BuildCacheArtifactRole.ImmutableArtifact),
                    new BuildCachePublisher(taskRoot, BuildCacheArtifactRole.ProcessWorkingDirectory),
                    workspaces
                ],
                engine,
                token
            );
            TaskRuntimePreparation.RegisterWorkspaceReader(load, artifacts, token);
            TaskRuntimeRequestSnapshot initial = m_taskRuntimeRequestKey.Capture(project, artifacts, targets, properties, token);
            bool restoreRequired = initial.needsRestore;
            bool restoreRequested = targets.Contains("Restore", StringComparer.OrdinalIgnoreCase);
            string? request = restoreRequired ? null : initial.key;
            if (request is not null && (scope.Read(request, load, cancellationToken: token)
                                        ?? m_taskRuntimePreparation.ReadRequest(cache, request, load, token)) is ITaskItem[] reused
            ) {
                TargetOutputs = reused;
                scope.Register(request, reused);
                Log.LogMessage(MessageImportance.High, "INNO-TASK-RUNTIME reused {0}", request);
                return true;
            }
            FileLease? ownership = null;
            engine.Yield();
            try
            {
                ownership = FileLease.AcquireAsync(
                    artifacts + ".lock",
                    Timeout.InfiniteTimeSpan,
                    token
                ).AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    engine.Reacquire();
                }
                catch
                {
                    ownership?.Dispose();
                    throw;
                }
            }
            using (ownership)
            {
                token.ThrowIfCancellationRequested();
                workspaces.BeginWorkingDirectory(artifacts, artifacts + ".lock", null, token);
                if (restoreRequired || restoreRequested)
                {
                    BuildEngineResult restored = engine.BuildProjectFilesInParallel(
                        [project],
                        ["Restore"],
                        [RestoreProperties(properties)],
                        [removed],
                        [null!],
                        returnTargetOutputs: false
                    );
                    token.ThrowIfCancellationRequested();
                    if (!restored.Result)
                    {
                        return false;
                    }
                }
                TaskRuntimeRequestSnapshot restoredInputs = restoreRequired || restoreRequested
                                                            ? m_taskRuntimeRequestKey.Capture(
                                                                project,
                                                                artifacts,
                                                                targets,
                                                                properties,
                                                                token
                                                            )
                                                            : initial;
                foreach (TaskRuntimeRestoreRequest inputRestore in restoredInputs.restoreRequests
                    .DistinctBy(static input => (
                        input.project + "|" + string.Join(
                            ";",
                            input.properties
                                .OrderBy(static property => property.Key, StringComparer.OrdinalIgnoreCase)
                                .Select(static property => property.Key + "=" + property.Value)
                        )
                    ))
                ) {
                    var inputProperties = new Hashtable(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, string> property in inputRestore.properties)
                    {
                        inputProperties[property.Key] = property.Value;
                    }
                    BuildEngineResult restored = engine.BuildProjectFilesInParallel(
                        [inputRestore.project],
                        ["Restore"],
                        [RestoreProperties(inputProperties)],
                        [inputRestore.removedProperties
                            .Where(static name => !name.Equals("ExcludeRestorePackageImports", StringComparison.OrdinalIgnoreCase))
                            .ToArray()],
                        [null!],
                        returnTargetOutputs: false
                    );
                    token.ThrowIfCancellationRequested();
                    if (!restored.Result)
                    {
                        return false;
                    }
                }
                TaskRuntimeRequestSnapshot locked = restoredInputs != initial && restoredInputs.restoreRequests.Count == 0
                                                    ? restoredInputs
                                                    : m_taskRuntimeRequestKey.Capture(project, artifacts, targets, properties, token);
                if (locked.needsRestore)
                {
                    throw new InvalidOperationException("Task-runtime dependencies are not restored.");
                }
                if (!restoreRequested && !restoreRequired && request is not null && locked.key != request)
                {
                    throw new InvalidOperationException("Task-runtime inputs changed while waiting for build ownership.");
                }
                request = locked.key;
                if ((scope.Read(request, load, cancellationToken: token)
                     ?? m_taskRuntimePreparation.ReadRequest(cache, request, load, token)) is ITaskItem[] completed
                ) {
                    TargetOutputs = completed;
                    scope.Register(request, completed);
                    Log.LogMessage(MessageImportance.High, "INNO-TASK-RUNTIME reused {0}", request);
                    return true;
                }
                string[] compilationTargets = targets
                    .Where(static target => !target.Equals("Restore", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (compilationTargets.Length == 0)
                {
                    throw new ArgumentException("Task-runtime preparation requires a publication target after restore.", nameof(Targets));
                }
                IReadOnlyDictionary<string, string> content = locked.CaptureContent(project, token);
                BuildEngineResult result = engine.BuildProjectFilesInParallel(
                    [project],
                    compilationTargets,
                    [properties],
                    [removed],
                    [null!],
                    returnTargetOutputs: true
                );
                token.ThrowIfCancellationRequested();
                if (!result.Result)
                {
                    return false;
                }
                TargetOutputs = result.TargetOutputsPerProject.SelectMany(static projectOutputs => projectOutputs.Values)
                    .SelectMany(static output => output)
                    .ToArray();
                if (TargetOutputs.Length == 0)
                {
                    throw new InvalidDataException("The task project returned no runtime closure.");
                }
                TaskRuntimeRequestSnapshot compiled = m_taskRuntimeRequestKey.Capture(project, artifacts, targets, properties, token);
                if (!locked.MatchesCompilation(compiled, content, project, token))
                {
                    throw new InvalidOperationException(
                        "Task-runtime inputs changed during compilation; its preparation was not cached. "
                        + locked.DescribeChanges(compiled)
                    );
                }
                request = compiled.key;
                TargetOutputs = m_taskRuntimePreparation.Publish(cache, TargetOutputs, scope, load, token);
                TaskRuntimePreparation.RegisterReader(
                    load,
                    TargetOutputs.Single(static item => item.GetMetadata("RelativePath") == "Inno.Build.Tasks.dll").ItemSpec
                );
                workspaces.Record(artifacts, artifacts + ".lock", [], null, null, token);
                scope.Register(request, TargetOutputs);
                m_taskRuntimePreparation.RecordRequest(cache, request, TargetOutputs);
                Log.LogMessage(MessageImportance.High, "INNO-TASK-RUNTIME prepared {0}", request);
            }
            return true;
        }
        catch (Exception exception)
        {
            Log.LogErrorFromException(exception, showStackTrace: true);
            return false;
        }
        finally
        {
            foreach (FileLease activity in ownerUses)
            {
                activity.Dispose();
            }
            lock (m_cancellationGate)
            {
                m_finished = true;
                m_cancellation.Dispose();
            }
        }
    }

    /// <summary>
    /// Cancels an ownership wait without racing retirement of the cancellation source.
    /// </summary>
    public void Cancel()
    {
        lock (m_cancellationGate)
        {
            if (!m_finished)
            {
                m_cancellation.Cancel();
            }
        }
    }

    private IDictionary FreezeProperties(
        string artifacts,
        IReadOnlyList<string> removed
    ) {
        var properties = new Hashtable(StringComparer.OrdinalIgnoreCase);
        if (BuildEngine is IBuildEngine6 engine)
        {
            foreach (KeyValuePair<string, string> property in engine.GetGlobalProperties())
            {
                if (!removed.Contains(property.Key, StringComparer.OrdinalIgnoreCase))
                {
                    properties[property.Key] = property.Value;
                }
            }
        }
        var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string property in Properties)
        {
            int separator = property.IndexOf('=');
            if (separator <= 0 || !explicitNames.Add(property[..separator]))
            {
                throw new ArgumentException("Task properties require unique name=value declarations.");
            }
            string name = property[..separator];
            if (string.Equals(name, "ArtifactsPath", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("The task artifact owner cannot be overridden.");
            }
            properties[name] = property[(separator + 1)..];
        }
        properties["ArtifactsPath"] = artifacts;
        // The private compiler workspace must not outlive this request in a shared server.
        properties["UseSharedCompilation"] = "false";
        properties["ExcludeRestorePackageImports"] = "false";
        return properties;
    }

    private static FileLease[] AcquireOwnerUses(
        IReadOnlyList<BuildCachePublisher> publishers,
        IBuildEngine4 engine,
        CancellationToken cancellationToken
    ) {
        var activities = new Stack<FileLease>();
        engine.Yield();
        try
        {
            foreach (BuildCachePublisher publisher in publishers.OrderBy(
                static entry => entry.Describe("task-runtime").coordinationPath,
                StringComparer.Ordinal
            )) {
                activities.Push(publisher.AcquireUseAsync(cancellationToken).AsTask().GetAwaiter().GetResult());
            }
        }
        catch
        {
            while (activities.TryPop(out FileLease? activity))
            {
                activity.Dispose();
            }
            throw;
        }
        finally
        {
            try
            {
                engine.Reacquire();
            }
            catch
            {
                while (activities.TryPop(out FileLease? activity))
                {
                    activity.Dispose();
                }
                throw;
            }
        }
        return activities.ToArray();
    }

    private static IDictionary RestoreProperties(IDictionary compilationProperties)
    {
        var properties = new Hashtable(compilationProperties, StringComparer.OrdinalIgnoreCase)
        {
            // NuGet restore must not populate the build engine's compilation evaluation cache
            // with package content items from the imports it is about to replace.
            ["ExcludeRestorePackageImports"] = "true"
        };
        return properties;
    }

    private static string RequireAbsolute(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!Path.IsPathFullyQualified(value))
        {
            throw new ArgumentException("Task-runtime ownership requires absolute locations.");
        }
        return Path.GetFullPath(value);
    }
}
