using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Serves authenticated, sequential requests on a private worker's inherited pipes.
/// </summary>
/// <param name="role">
/// The capability selected by the executable.
/// </param>
/// <param name="projectDirectory">
/// The project root expected by the worker.
/// </param>
public sealed class ScriptRoleServer(
    ScriptWorkerRole role,
    string projectDirectory
) {
    /// <summary>
    /// Authenticates the launcher before invoking any project code.
    /// </summary>
    /// <param name="handler">
    /// Processes one revision and request within its remaining lifetime.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the server and cancels active work.
    /// </param>
    /// <returns>
    /// A task completing when the owner closes the pipe.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The launch or message did not authenticate, expired or regressed.
    /// </exception>
    public Task RunAsync(
        Func<long, byte[], CancellationToken, Task<byte[]>> handler,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(handler);
        return RunInteractiveAsync(
            (
                revision,
                payload,
                _,
                token
            ) => handler(revision, payload, token),
            cancellationToken
        );
    }

    /// <summary>
    /// Serves requests whose worker may yield a question and continue with the next authenticated owner reply.
    /// </summary>
    /// <param name="handler">
    /// Processes a revision and payload. The exchange is valid sequentially within this request's original deadline.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the server and active request.
    /// </param>
    /// <returns>
    /// A task completing when the owner disconnects.
    /// </returns>
    public async Task RunInteractiveAsync(
        Func<long, byte[], Func<byte[], Task<byte[]>>, CancellationToken, Task<byte[]>> handler,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(handler);
        string? launch = Environment.GetEnvironmentVariable(ScriptRoleConnection.SECRET_NAME);
        Environment.SetEnvironmentVariable(ScriptRoleConnection.SECRET_NAME, null);
        if (launch is null || !Enum.IsDefined(role))
        {
            throw new InvalidDataException("Missing private role launch.");
        }

        using Stream input = Console.OpenStandardInput();
        using Stream output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        Console.SetIn(TextReader.Null);
        using var connection = new ScriptRoleConnection(input, output, role, projectDirectory, Convert.FromBase64String(launch));
        // Authoring callbacks own thread-affine editor interactions across successive requests.
        bool keepOwner = role == ScriptWorkerRole.Authoring;
        using (CancellationTokenSource handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(30));
            await connection.AcceptAsync(handshake.Token).ConfigureAwait(keepOwner);
        }

        long previous = 0;
        while (await connection.ReceiveAsync(false, cancellationToken).ConfigureAwait(keepOwner) is { } request)
        {
            if (request.ticket.revision < previous)
            {
                throw new InvalidDataException("The project revision regressed.");
            }
            previous = request.ticket.revision;
            using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromTicks(Math.Max(0, request.ticket.deadline - DateTime.UtcNow.Ticks)));
            ScriptRoleConnection.Ticket ticket = request.ticket;
            byte[] result = await handler(previous, request.payload, ExchangeAsync, budget.Token).ConfigureAwait(keepOwner);
            await connection.SendAsync(ticket, result, response: true, budget.Token).ConfigureAwait(keepOwner);

            async Task<byte[]> ExchangeAsync(byte[] question)
            {
                await connection.SendAsync(ticket, question, response: true, budget.Token).ConfigureAwait(false);
                ScriptRoleConnection.Message? reply = await connection.ReceiveAsync(false, budget.Token).ConfigureAwait(false);
                if (reply is null || reply.ticket.revision != ticket.revision)
                {
                    throw new InvalidDataException("The worker continuation requires the active revision.");
                }
                ticket = reply.ticket;
                return reply.payload;
            }
        }
    }
}
