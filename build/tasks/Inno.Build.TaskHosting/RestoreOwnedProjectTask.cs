using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Inno.Core.IO;

namespace Inno.Build.TaskHosting;

/// <summary>
/// Coordinates SDK restore writes for explicitly selected project closures.
/// Parent solution entry points are excluded from these owned restores.
/// </summary>
public sealed class RestoreOwnedProjectTask : Task, ICancelableTask
{
    private readonly FileLeaseSource m_leases = new();
    private readonly object m_gate = new();
    private readonly CancellationTokenSource m_cancellation = new();
    private bool m_finished;

    /// <summary>
    /// Gets or sets projects with explicit AdditionalProperties and GlobalPropertiesToRemove metadata.
    /// </summary>
    [Required]
    public ITaskItem[] Projects { get; set; } = [];

    /// <summary>
    /// Gets or sets the absolute lock belonging to all writers of the shared restore graph.
    /// The lock file remains after release.
    /// </summary>
    [Required]
    public string LockPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets explicit name=value restore properties, independent of product discovery.
    /// </summary>
    public string[] Properties { get; set; } = [];

    /// <summary>
    /// Waits outside the MSBuild node, then restores under exclusive cross-process write ownership.
    /// </summary>
    /// <returns>
    /// True after every requested restore succeeds; false with a logged failure or cancellation.
    /// </returns>
    public override bool Execute()
    {
        FileLease? ownership = null;
        try
        {
            if (BuildEngine is not IBuildEngine3 engine || !Path.IsPathFullyQualified(LockPath))
            {
                throw new ArgumentException("Owned restore requires an MSBuild node and an absolute write-owner lock.");
            }
            if (Projects.Length == 0)
            {
                throw new ArgumentException("Owned restore requires at least one explicitly selected project.");
            }
            CancellationToken token = m_cancellation.Token;
            token.ThrowIfCancellationRequested();
            var projects = new List<string>(Projects.Length);
            var globals = new List<IDictionary>(Projects.Length);
            foreach (ITaskItem project in Projects)
            {
                string path = project.GetMetadata("FullPath");
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("An owned restore project is missing.", path);
                }
                var properties = new Hashtable(StringComparer.OrdinalIgnoreCase);
                Apply(project.GetMetadata("AdditionalProperties").Split(';', StringSplitOptions.RemoveEmptyEntries), properties);
                Apply(Properties, properties);
                properties["ExcludeRestorePackageImports"] = "true";
                projects.Add(path);
                globals.Add(properties);
            }
            engine.Yield();
            try
            {
                ownership = m_leases.AcquireAsync(LockPath, Timeout.InfiniteTimeSpan, token)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                engine.Reacquire();
            }
            token.ThrowIfCancellationRequested();
            var removed = new IList<string>[projects.Count];
            var versions = new string[projects.Count];
            for (int index = 0; index < removed.Length; index++)
            {
                // NuGet static graph restore uses SolutionPath as its entry point when inherited
                // from an IDE. This operation owns the selected project closure instead.
                removed[index] = new[]
                {
                    "SolutionPath", "SolutionDir", "SolutionName", "SolutionFileName", "SolutionExt",
                    "RestoreGraphProjectInput", "_RestoreSolutionFileUsed"
                }
                    .Concat(
                        Projects[index].GetMetadata("GlobalPropertiesToRemove")
                            .Split(';', StringSplitOptions.RemoveEmptyEntries)
                    )
                    .Where(static name => !name.Equals("ExcludeRestorePackageImports", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            BuildEngineResult result = engine.BuildProjectFilesInParallel(
                projects.ToArray(),
                ["Restore"],
                globals.ToArray(),
                removed,
                versions,
                returnTargetOutputs: false
            );
            token.ThrowIfCancellationRequested();
            return result.Result;
        }
        catch (Exception failure)
        {
            Log.LogErrorFromException(failure, showStackTrace: true);
            return false;
        }
        finally
        {
            ownership?.Dispose();
            lock (m_gate)
            {
                m_finished = true;
                m_cancellation.Dispose();
            }
        }
    }

    /// <summary>
    /// Cancels this writer's ownership wait without canceling another active restore.
    /// </summary>
    public void Cancel()
    {
        lock (m_gate)
        {
            if (!m_finished)
            {
                m_cancellation.Cancel();
            }
        }
    }

    private void Apply(
        IEnumerable<string> declarations,
        IDictionary properties
    ) {
        foreach (string declaration in declarations)
        {
            int separator = declaration.IndexOf('=');
            if (separator <= 0)
            {
                throw new ArgumentException("Restore properties require explicit name=value declarations.");
            }
            properties[declaration[..separator]] = ProjectCollection.Unescape(declaration[(separator + 1)..]);
        }
    }
}
