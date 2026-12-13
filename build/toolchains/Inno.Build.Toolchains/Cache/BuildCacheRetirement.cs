using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

internal sealed class BuildCacheRetirement
{
    private readonly BuildCachePaths m_cachePaths = new();
    private readonly BuildCacheFileInventory m_buildCacheFileInventory = new();
    private readonly BuildCacheInventory.Reader m_buildCacheInventoryReader = new();

    internal async ValueTask<BuildCacheCleanupResult> ExecuteAsync(
        string workspace,
        IReadOnlyList<BuildCacheOwnerDescriptor> owners,
        BuildCachePolicy policy,
        IReadOnlyList<BuildCacheArtifactDescriptor> candidates,
        CancellationToken cancellationToken
    ) {
        var leases = new FileLeaseSource();
        List<string> retired = [];
        var skipped = new HashSet<string>(m_cachePaths.comparer);
        var failures = new Dictionary<string, string>(m_cachePaths.comparer);
        List<FileLease> ownerLeases = [];
        var artifactLeases = new Dictionary<string, FileLease>(m_cachePaths.comparer);
        Dictionary<string, BuildCacheArtifactDescriptor> proposed = candidates.ToDictionary(
            static entry => entry.directory,
            m_cachePaths.comparer
        );
        long reclaimed = 0;
        Stopwatch elapsed = Stopwatch.StartNew();
        bool limited = false;
        using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(policy.timeBudget);
        try
        {
            foreach (BuildCacheOwnerDescriptor owner in owners.OrderBy(static entry => entry.coordinationPath, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= policy.timeBudget)
                {
                    return new([], proposed.Keys, failures, 0, true);
                }
                try
                {
                    m_cachePaths.RequireChild(owner.directory, owner.coordinationPath);
                    ownerLeases.Add(
                        await leases.AcquireAsync(owner.coordinationPath, TimeSpan.Zero, cancellationToken).ConfigureAwait(false)
                    );
                }
                catch (TimeoutException)
                {
                    // A changing owner may introduce cross-owner dependencies; defer the complete operation.
                    return new([], proposed.Keys, failures, 0, false);
                }
            }
            BuildCacheInventory fresh = m_buildCacheInventoryReader.Read(workspace, owners, bounded.Token);
            HashSet<string> protectedPaths = fresh.Protect(fresh.roots);
            protectedPaths.UnionWith(fresh.Protect(fresh.artifacts.Keys.Except(proposed.Keys, m_cachePaths.comparer)));
            List<string> active = [];
            foreach (string path in fresh.artifacts.Keys
                .Where(path => proposed.ContainsKey(path) && !protectedPaths.Contains(path))
                .Order(StringComparer.Ordinal)
            ) {
                cancellationToken.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= policy.timeBudget)
                {
                    return new([], proposed.Keys, failures, 0, true);
                }
                try
                {
                    m_cachePaths.RequireChild(fresh.artifacts[path].owner.directory, path);
                    artifactLeases.Add(
                        path,
                        await leases.AcquireAsync(
                            fresh.artifacts[path].artifact.leasePath,
                            TimeSpan.Zero,
                            cancellationToken
                        ).ConfigureAwait(false)
                    );
                }
                catch (TimeoutException)
                {
                    active.Add(path);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    failures[path] = failure.Message;
                    active.Add(path);
                }
            }
            protectedPaths.UnionWith(fresh.Protect(active));
            // An active parent keeps its dependencies available to the original owner.
            foreach (string path in protectedPaths)
            {
                if (artifactLeases.Remove(path, out FileLease? lease))
                {
                    lease.Dispose();
                }
            }
            foreach (string path in fresh.retirementOrder.Where(proposed.ContainsKey))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (elapsed.Elapsed >= policy.timeBudget)
                {
                    limited = true;
                    break;
                }
                (BuildCacheOwnerDescriptor owner, BuildCacheArtifactDescriptor artifact) current = fresh.artifacts[path];
                BuildCacheArtifactDescriptor original = proposed[path];
                if (protectedPaths.Contains(path) || !artifactLeases.ContainsKey(path)
                    || original.bytes != current.artifact.bytes || original.lastUseUtc != current.artifact.lastUseUtc
                    || original.targetID != current.artifact.targetID || original.role != current.artifact.role
                    || !m_cachePaths.comparer.Equals(original.leasePath, current.artifact.leasePath)
                    || !original.dependencies.SequenceEqual(current.artifact.dependencies, m_cachePaths.comparer)
                ) {
                    skipped.Add(path);
                    continue;
                }
                try
                {
                    m_cachePaths.RequireChild(workspace, current.owner.directory);
                    m_cachePaths.RequireChild(current.owner.directory, path);
                    if (!Directory.Exists(path))
                    {
                        skipped.Add(path);
                        continue;
                    }
                    // Inspect every nested entry before recursive removal; do not follow junctions.
                    long actualBytes = m_buildCacheFileInventory.Measure(path, current.artifact.role, bounded.Token);
                    Directory.Delete(path, recursive: true);
                    reclaimed = checked(reclaimed + actualBytes);
                    retired.Add(path);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    failures[path] = failure.Message;
                    protectedPaths.UnionWith(fresh.Protect([path]));
                }
            }
            // Close leaf handles before unlinking them, while every owner gate remains exclusive.
            foreach (FileLease lease in artifactLeases.Values)
            {
                lease.Dispose();
            }
            artifactLeases.Clear();
            foreach (BuildCacheOwnerDescriptor owner in owners.OrderBy(static owner => owner.coordinationPath, StringComparer.Ordinal))
            {
                bounded.Token.ThrowIfCancellationRequested();
                try
                {
                    owner.RetireMetadata(bounded.Token);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or TimeoutException
                                                or InvalidDataException or JsonException)
                {
                    // Payload retirement has already committed. Keep invalid metadata and report
                    // the failure without losing completed work or another owner's cleanup result.
                    failures[owner.directory] = failure.Message;
                }
            }
            try
            {
                var progress = new BuildCacheInventoryProgress(workspace, readOnly: false);
                progress.PruneRetired(owners, bounded.Token);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or TimeoutException
                                            or InvalidDataException or JsonException)
            {
                failures[Path.Combine(workspace, "artifacts", "cache-owners", "inventory")] = failure.Message;
            }
            skipped.UnionWith(proposed.Keys.Except(retired, m_cachePaths.comparer));
            return new(retired, skipped, failures, reclaimed, limited);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(retired, proposed.Keys.Except(retired, m_cachePaths.comparer), failures, reclaimed, true);
        }
        finally
        {
            foreach (FileLease lease in artifactLeases.Values.Reverse())
            {
                lease.Dispose();
            }
            for (int index = ownerLeases.Count - 1; index >= 0; index--)
            {
                ownerLeases[index].Dispose();
            }
        }
    }
}
