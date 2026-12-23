using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetPipeline
{
    /// <summary>
    /// Tries to resolve a named artifact output.
    /// </summary>
    /// <param name="persistentID">
    /// The artifact owner identity.
    /// </param>
    /// <param name="outputName">
    /// The named output.
    /// </param>
    /// <param name="artifact">
    /// The output information when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the output exists.
    /// </returns>
    public bool TryGetArtifact(
        Guid persistentID,
        string outputName,
        out AssetArtifactInfo? artifact
    ) => GetLoader().TryGetArtifact(persistentID, outputName, out artifact);

    /// <summary>
    /// Acquires one verified authoring artifact generation for an explicit lifetime.
    /// </summary>
    /// <param name="persistentID">
    /// Persistent identity of the artifact owner.
    /// </param>
    /// <param name="outputName">
    /// Stable artifact output name.
    /// </param>
    /// <returns>
    /// A lease over the currently committed immutable artifact generation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the requested artifact is unavailable.
    /// </exception>
    public ArtifactLease AcquireArtifact(
        Guid persistentID,
        string outputName
    ) => GetLoader().AcquireArtifact(persistentID, outputName);

    /// <summary>
    /// Runs an aggregate asset build using the processor registered for a definition.
    /// </summary>
    /// <param name="definition">
    /// The build definition asset.
    /// </param>
    /// <param name="inputs">
    /// The immutable input catalog snapshots.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for the candidate build.
    /// </param>
    /// <returns>
    /// The content-addressed output bundle key.
    /// </returns>
    public ValueTask<AssetArtifactKey> BuildAsync(
        AssetObject definition,
        IReadOnlyList<AssetInfo> inputs,
        CancellationToken cancellationToken = default
    ) {
        EnsureOwnerThread();
        using IDisposable operationScope = AcquireOperation();
        return GetLoader().BuildAsync(definition, inputs, cancellationToken);
    }

    /// <summary>
    /// Exports the current source-free runtime catalog and its exact artifact closure.
    /// </summary>
    /// <param name="destinationContentRoot">
    /// Empty destination for the deployed asset database.
    /// </param>
    /// <returns>
    /// Counts and source identities for the deployed runtime snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when runtime artifacts are incomplete, a deployed reference is authoring-only,
    /// or a transitive authoring input has failed or changed since import. Last-good inputs do not certify an export.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when the destination is not empty or cannot be written.
    /// </exception>
    [ScriptingApiIgnore]
    public AssetRuntimeContentInfo ExportRuntimeArtifacts(string destinationContentRoot)
    {
        EnsureOwnerThread();
        using IDisposable operationScope = AcquireOperation();
        WaitForIdle();
        using SerializationGeneration serialization = m_serialization.CaptureGeneration();
        return GetLoader().ExportRuntimeArtifacts(destinationContentRoot, serialization, CancellationToken.None);
    }

    /// <summary>
    /// Exports a runtime-only artifact snapshot on a worker without loading artifact files into memory.
    /// </summary>
    /// <param name="destinationContentRoot">
    /// The empty destination that receives the runtime asset database.
    /// </param>
    /// <param name="cancellationToken">
    /// The token checked while individual artifact files are copied.
    /// </param>
    /// <returns>
    /// A task that completes with counts and source identities for the captured runtime snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when runtime artifacts are incomplete, transitive authoring inputs have failed or become stale,
    /// or the asset service is not available.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested before export completes.
    /// </exception>
    /// <remarks>
    /// Keeps generation admission and serialization pinned until the worker completes, fails or cancels.
    /// A pending or faulted generation cannot start a new export.
    /// </remarks>
    [ScriptingApiIgnore]
    public Task<AssetRuntimeContentInfo> ExportRuntimeArtifactsAsync(
        string destinationContentRoot,
        CancellationToken cancellationToken = default
    ) => RunRuntimeExportAsync(
        (
            loader,
            serialization
        ) => loader.ExportRuntimeArtifacts(destinationContentRoot, serialization, cancellationToken),
        hasRetainedSnapshot: false,
        cancellationToken: cancellationToken
    );

    /// <summary>
    /// Validates current runtime inputs and exports them when a retained snapshot has a different identity.
    /// </summary>
    /// <param name="destinationContentRoot">
    /// An empty destination. A matching snapshot leaves it empty.
    /// </param>
    /// <param name="existingIdentity">
    /// The identity of the caller's retained immutable snapshot, or null to export unconditionally.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels validation or export before the result is returned.
    /// </param>
    /// <returns>
    /// The verified identity of the current content closure.
    /// </returns>
    /// <remarks>
    /// A retained snapshot checks the committed catalog and drains pending watcher changes at the call boundary.
    /// Later notifications belong to the next update. The worker validates transitive inputs before reusing the snapshot.
    /// </remarks>
    [ScriptingApiIgnore]
    public Task<string> ExportRuntimeArtifactsIfChangedAsync(
        string destinationContentRoot,
        string? existingIdentity,
        CancellationToken cancellationToken = default
    ) => RunRuntimeExportAsync(
        (
            loader,
            serialization
        ) => loader.ExportRuntimeArtifactsIfChanged(destinationContentRoot, existingIdentity, serialization, cancellationToken),
        hasRetainedSnapshot: !string.IsNullOrEmpty(existingIdentity),
        cancellationToken: cancellationToken
    );

    /// <summary>
    /// Exports the committed runtime catalog without waiting for the source watcher to settle.
    /// The caller must reject the result if its asset generation is superseded.
    /// </summary>
    /// <param name="prepareDestination">
    /// Prepares an empty destination and returns its retained snapshot identity, if available.
    /// Runs on the background Jobs lane.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels export.
    /// </param>
    /// <returns>
    /// The verified identity of the committed runtime content.
    /// </returns>
    [ScriptingApiIgnore]
    public Task<string> ExportCommittedRuntimeArtifactsAsync(
        Func<(string destinationContentRoot, string? existingIdentity)> prepareDestination,
        CancellationToken cancellationToken = default
    ) => RunRuntimeExportAsync(
        (
            loader,
            serialization
        ) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string destinationContentRoot, string? existingIdentity) = prepareDestination();
            return loader.ExportRuntimeArtifactsIfChanged(destinationContentRoot, existingIdentity, serialization, cancellationToken);
        },
        hasRetainedSnapshot: false,
        committedOnly: true,
        cancellationToken
    );

    private async Task<T> RunRuntimeExportAsync<T>(
        Func<AssetLoader, SerializationGeneration, T> export,
        bool hasRetainedSnapshot,
        bool committedOnly = false,
        CancellationToken cancellationToken = default
    ) {
        EnsureOwnerThread();
        using IDisposable operationScope = m_generations.AcquireRead("export runtime artifacts");
        cancellationToken.ThrowIfCancellationRequested();
        // A warm Play handoff already reconciled the catalog. Avoid sleeping through two watcher
        // intervals for an empty queue. The loader serializes export against in-flight work.
        if (!committedOnly && (!hasRetainedSnapshot || GetFileSystem().hasPendingChanges))
        {
            WaitForIdle();
        }
        AssetLoader loader = GetLoader();
        using SerializationGeneration serialization = m_serialization.CaptureGeneration();
        return await JobResourceManager.instance.RunAsync(
            () => export(loader, serialization),
            cancellationToken
        ).ConfigureAwait(false);
    }

    private void CollectArtifactsIfDue(
        AssetLoader loader,
        bool force
    ) {
        if (m_options.mode == AssetPipelineMode.RuntimeArtifacts)
        {
            return;
        }
        TimeSpan grace = m_cacheOptions.garbageCollectionGracePeriod;
        long limit = m_cacheOptions.maximumSizeBytes;
        if (m_artifactInventory is { } pending)
        {
            if (!force && !pending.IsCompleted)
            {
                return;
            }
            AssetArtifactStore.ArtifactDirectory[] inventory = FinishArtifactInventory(pending);
            if (!force)
            {
                // Only the owner decides what can be removed, using live retention and metadata.
                _ = loader.CollectArtifacts(inventory, grace, limit);
                return;
            }
        }
        long now = Environment.TickCount64;
        if (!force && now - m_lastArtifactCollectionTimestamp < 60_000)
        {
            return;
        }
        m_lastArtifactCollectionTimestamp = now;
        if (force)
        {
            _ = loader.CollectArtifacts(grace, limit);
            return;
        }
        // Directory traversal must never hold the loader gate or block an interactive frame.
        m_artifactInventory = JobResourceManager.instance.RunAsync(() => loader.InventoryArtifacts(limit > 0));
    }

    private AssetArtifactStore.ArtifactDirectory[] FinishArtifactInventory(Task<AssetArtifactStore.ArtifactDirectory[]> pending)
    {
        m_artifactInventory = null;
        try
        {
            return pending.GetAwaiter().GetResult();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A concurrent import or removal can invalidate a traversal. Never prune from partial data.
            return [];
        }
    }
}
