using System;
using System.Buffers;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Extensibility.Modules;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Connects the private execution role of the installed Editor to its launching process.
/// </summary>
public static class ScriptExecutionWorker
{
    /// <summary>
    /// Identifies the private role before it enters normal Editor composition.
    /// </summary>
    public const string ARGUMENT = "--script-execution-worker";

    internal const string PIPE_VARIABLE = "INNO_SCRIPT_EXECUTION_PIPE";
    internal const string SECRET_VARIABLE = "INNO_SCRIPT_EXECUTION_SECRET";
    internal const PipeOptions PIPE_OPTIONS = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    internal static readonly TimeSpan STARTUP_TIMEOUT = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Authenticates the launching Editor and serves its generation until the connection closes.
    /// </summary>
    /// <param name="productBuildID">
    /// The build identity of this installed product entry.
    /// </param>
    /// <param name="serve">
    /// The worker composition entry, called once after handshake with the authenticated identity and borrowed channel.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup and the active worker service.
    /// </param>
    /// <returns>
    /// A task that completes after worker service and connection teardown.
    /// </returns>
    public static async Task RunAsync(
        Guid productBuildID,
        Func<ScriptExecutionIdentity, ScriptExecutionChannel, CancellationToken, Task> serve,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(serve);
        string? pipeName = Environment.GetEnvironmentVariable(PIPE_VARIABLE);
        string? encoded = Environment.GetEnvironmentVariable(SECRET_VARIABLE);
        Environment.SetEnvironmentVariable(PIPE_VARIABLE, null);
        Environment.SetEnvironmentVariable(SECRET_VARIABLE, null);
        var secret = new byte[HMACSHA256.HashSizeInBytes];
        if (!Guid.TryParseExact(pipeName, "N", out _)
            || encoded is not { Length: HMACSHA256.HashSizeInBytes * 2 }
            || Convert.FromHexString(encoded, secret, out _, out _) != OperationStatus.Done
        ) {
            CryptographicOperations.ZeroMemory(secret);
            throw new InvalidDataException("Script execution requires a private launch from the Editor.");
        }
        using var pipe = new NamedPipeClientStream(".", pipeName!, PipeDirection.InOut, PIPE_OPTIONS);
        var channel = new ScriptExecutionChannel(pipe, pipe);
        ScriptExecutionIdentity identity;
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(STARTUP_TIMEOUT);
            await pipe.ConnectAsync(startup.Token).ConfigureAwait(false);
            identity = await ScriptExecutionHandshake.AcceptAsync(channel, productBuildID, secret, startup.Token).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
        await serve(identity, channel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads the project's verified assembly modules into this worker's initially empty module host.
    /// </summary>
    /// <param name="productBuildID">
    /// The build identity of the installed Editor entry.
    /// </param>
    /// <param name="projectDirectory">
    /// The launch-selected project directory.
    /// </param>
    /// <param name="modules">
    /// The worker-owned module host, already configured with local catalog participants.
    /// </param>
    /// <param name="createModuleSource">
    /// Creates a module source restricted to the supplied verified artifact directory.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup and the active worker.
    /// </param>
    /// <returns>
    /// Completion after the Editor closes the connection and the worker can exit.
    /// </returns>
    public static Task RunCompilationAsync(
        Guid productBuildID,
        string projectDirectory,
        ModuleHost modules,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(createModuleSource);
        return RunAsync(productBuildID, ServeAsync, cancellationToken);

        async Task ServeAsync(
            ScriptExecutionIdentity _,
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            ScriptExecutionGeneration generation = await ScriptExecutionGeneration
                .ReceiveAsync(channel, cancellationToken)
                .ConfigureAwait(false);
            string directory = await ScriptExecutionArtifacts
                .VerifyAsync(projectDirectory, generation, cancellationToken)
                .ConfigureAwait(false);
            IModuleSource[] sources = generation.modules.Select(module => createModuleSource(module, directory)).ToArray();
            if (sources.Length != 0)
            {
                using AssemblyReloadSession load = modules.BeginReload(sources);
                load.Activate();
                load.Complete();
            }
            await ScriptExecutionGeneration.AcknowledgeAsync(channel, cancellationToken).ConfigureAwait(false);
            if (await channel.ReadAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new InvalidDataException("The script execution worker received an unsupported command.");
            }
        }
    }
}
