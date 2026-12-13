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
    public async Task RunAsync(
        Func<long, byte[], CancellationToken, Task<byte[]>> handler,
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
        using (CancellationTokenSource handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(30));
            await connection.AcceptAsync(handshake.Token).ConfigureAwait(false);
        }

        long previous = 0;
        while (await connection.ReceiveAsync(false, cancellationToken).ConfigureAwait(false) is { } request)
        {
            if (request.ticket.revision < previous)
            {
                throw new InvalidDataException("The project revision regressed.");
            }
            previous = request.ticket.revision;
            using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromTicks(Math.Max(0, request.ticket.deadline - DateTime.UtcNow.Ticks)));
            byte[] result = await handler(previous, request.payload, budget.Token).ConfigureAwait(false);
            await connection.SendAsync(request.ticket, result, response: true, budget.Token).ConfigureAwait(false);
        }
    }
}
