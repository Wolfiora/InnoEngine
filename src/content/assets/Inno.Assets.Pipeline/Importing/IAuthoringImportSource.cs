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
