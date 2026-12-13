using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Identifies the artifact closure prepared by the authenticated candidate.
/// </summary>
/// <param name="revision">
/// The compiler's content key for this closure.
/// </param>
/// <param name="directoryID">
/// The process-owned directory claim carrying the closure.
/// </param>
/// <param name="artifacts">
/// The relative artifact names and SHA-256 fingerprints.
/// </param>
/// <param name="modules">
/// The ordered module graph consuming the closure.
/// </param>
/// <param name="contentPack">
/// The runtime content pack included in the artifact inventory, or null for a generation without deployed assets.
/// </param>
public sealed record ScriptExecutionGeneration(
    string revision,
    Guid directoryID,
    IReadOnlyDictionary<string, string> artifacts,
    IReadOnlyList<ScriptExecutionModule> modules,
    string? contentPack = null
) {
    private const byte PREPARE = 1;
    private const byte PREPARED = 2;

    /// <summary>
    /// Sends the closure and waits until the worker has accepted it.
    /// </summary>
    /// <param name="channel">
    /// The authenticated candidate connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation.
    /// </param>
    /// <returns>
    /// Completion after the candidate acknowledges the closure.
    /// </returns>
    public async Task PrepareAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(this, ScriptExecutionJsonContext.Default.ScriptExecutionGeneration);
        var request = new byte[json.Length + 1];
        request[0] = PREPARE;
        json.CopyTo(request, 1);
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false);
        if (response is not [PREPARED])
        {
            throw new InvalidDataException("The script execution worker did not accept the generation.");
        }
    }

    /// <summary>
    /// Receives and acknowledges the closure on one authenticated connection.
    /// </summary>
    public sealed class Receiver
    {
        /// <summary>
        /// Receives the candidate's single preparation request.
        /// </summary>
        /// <param name="channel">
        /// The authenticated candidate connection.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels preparation.
        /// </param>
        /// <returns>
        /// The closure described by the Editor.
        /// </returns>
        public async ValueTask<ScriptExecutionGeneration> ReceiveAsync(
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            ArgumentNullException.ThrowIfNull(channel);
            byte[]? request = await channel.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (request is not { Length: > 1 } || request[0] != PREPARE)
            {
                throw new InvalidDataException("The script execution worker expected a generation preparation request.");
            }
            return JsonSerializer.Deserialize(request.AsSpan(1), ScriptExecutionJsonContext.Default.ScriptExecutionGeneration)
                   ?? throw new InvalidDataException("The script execution generation request is empty.");
        }

        /// <summary>
        /// Acknowledges that the worker has validated and loaded the closure.
        /// </summary>
        /// <param name="channel">
        /// The authenticated candidate connection.
        /// </param>
        /// <param name="cancellationToken">
        /// Cancels the acknowledgement.
        /// </param>
        /// <returns>
        /// Completion after the acknowledgement has been written.
        /// </returns>
        public ValueTask AcknowledgeAsync(
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            ArgumentNullException.ThrowIfNull(channel);
            return channel.WriteAsync(new byte[] { PREPARED }, cancellationToken);
        }
    }
}
