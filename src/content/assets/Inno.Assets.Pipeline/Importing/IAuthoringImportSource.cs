using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Routes detached source inputs to the worker owning this importer generation.
/// </summary>
public interface IAuthoringImportSource
{
    /// <summary>
    /// Gets whether this generation still accepts import requests.
    /// </summary>
    bool isAvailable { get; }

    /// <summary>
    /// Gets a digest of the verified deployment that implements these importers.
    /// </summary>
    string fingerprint { get; }

    /// <summary>
    /// Gets native source templates declared in this generation.
    /// </summary>
    IReadOnlyList<AuthoringDataType> dataTypes { get; }

    /// <summary>
    /// Gets the explicit creation templates supplied by this generation.
    /// </summary>
    IReadOnlyList<AuthoringAssetTemplate> templates => [];

    /// <summary>
    /// Gets child producers declared by this revision.
    /// </summary>
    IReadOnlyList<AuthoringContributor> contributors { get; }

    /// <summary>
    /// Instantiates the selected asset in its declaring process.
    /// </summary>
    /// <param name="typeID">
    /// Stable template type.
    /// </param>
    /// <returns>
    /// Initial native property bytes.
    /// </returns>
    Task<byte[]> CreateDataAsync(Guid typeID);

    /// <summary>
    /// Executes a published creation template with current project inputs.
    /// </summary>
    /// <param name="id">
    /// Stable template identifier from this generation.
    /// </param>
    /// <returns>
    /// Encoded source bytes for the host's create transaction.
    /// </returns>
    Task<byte[]> CreateTemplateAsync(string id);

    /// <summary>
    /// Requests serialized child assets from the declaring worker.
    /// </summary>
    /// <param name="id">
    /// Unique contributor identifier.
    /// </param>
    /// <param name="source">
    /// Frozen source inputs.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels staging before publication.
    /// </param>
    /// <returns>
    /// Children to commit with the parent.
    /// </returns>
    Task<AuthoringChildResult[]> ContributeAsync(
        string id,
        AuthoringSource source,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Requests an artifact without transferring catalog or document ownership.
    /// </summary>
    /// <param name="id">
    /// Published importer identifier.
    /// </param>
    /// <param name="source">
    /// Immutable source data captured by the host.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels staging before artifact publication.
    /// </param>
    /// <returns>
    /// Candidate runtime payload.
    /// </returns>
    Task<AuthoringImportResult> ImportAsync(
        string id,
        AuthoringSource source,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// Carries one detached import candidate.
/// </summary>
/// <param name="typeID">
/// Declared stable type, or empty for a binary asset.
/// </param>
/// <param name="state">
/// Serialized asset properties, empty for a binary asset.
/// </param>
/// <param name="outputs">
/// Named artifacts to commit together.
/// </param>
public sealed record AuthoringImportResult(
    Guid typeID,
    byte[] state,
    IReadOnlyDictionary<string, byte[]> outputs
);

/// <summary>
/// Carries serialized child properties and presentation to the import transaction.
/// </summary>
/// <param name="localID">
/// Stable local identity.
/// </param>
/// <param name="state">
/// Encoded child properties.
/// </param>
/// <param name="presentation">
/// Display metadata.
/// </param>
/// <param name="runtimePayload">
/// Runtime output bytes.
/// </param>
/// <param name="deploymentScope">
/// Requested deployment visibility.
/// </param>
public sealed record AuthoringChildResult(
    Guid localID,
    byte[] state,
    AssetChildPresentation presentation,
    byte[] runtimePayload,
    AssetDeploymentScope deploymentScope
);
