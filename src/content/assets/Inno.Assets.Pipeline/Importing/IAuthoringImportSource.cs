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
    Task<byte[]> ImportAsync(
        string id,
        AuthoringSource source,
        CancellationToken cancellationToken
    );
}
