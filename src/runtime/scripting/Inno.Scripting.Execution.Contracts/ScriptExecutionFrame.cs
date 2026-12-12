using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Advances one simulation frame on an authenticated, published execution channel.
/// </summary>
public static class ScriptExecutionFrame
{
    private const byte ADVANCE = 5;
    private const byte ADVANCED = 6;
    private const int REQUEST_SIZE = 1 + sizeof(float);

    /// <summary>
    /// Sends one frame and waits for the worker to finish advancing it.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="deltaTime">
    /// The non-negative finite elapsed time in seconds.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// Completion after the worker acknowledges the frame.
    /// </returns>
    public static async Task AdvanceAsync(
        ScriptExecutionChannel channel,
        float deltaTime,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        var request = new byte[REQUEST_SIZE];
        request[0] = ADVANCE;
        BinaryPrimitives.WriteSingleLittleEndian(request.AsSpan(1), deltaTime);
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        if (await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false) is not [ADVANCED])
        {
            throw new InvalidDataException("The script execution worker did not complete the frame.");
        }
    }

    /// <summary>
    /// Receives the next frame request.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels reception.
    /// </param>
    /// <returns>
    /// The requested elapsed time in seconds, or null when the Editor closes the connection.
    /// </returns>
    public static async ValueTask<float?> ReceiveAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[]? request = await channel.ReadAsync(REQUEST_SIZE, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return null;
        }
        if (request.Length != REQUEST_SIZE || request[0] != ADVANCE)
        {
            throw new InvalidDataException("The script execution worker expected a frame request.");
        }
        float deltaTime = BinaryPrimitives.ReadSingleLittleEndian(request.AsSpan(1));
        return float.IsFinite(deltaTime) && deltaTime >= 0
               ? deltaTime
               : throw new InvalidDataException("The script execution frame has an invalid elapsed time.");
    }

    /// <summary>
    /// Acknowledges completion of an admitted simulation frame.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels acknowledgement.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement is sent.
    /// </returns>
    public static ValueTask AcknowledgeAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.WriteAsync(new byte[] { ADVANCED }, cancellationToken);
    }
}
