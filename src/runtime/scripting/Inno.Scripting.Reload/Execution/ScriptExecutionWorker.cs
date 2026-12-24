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
public sealed class ScriptExecutionWorker
{
    /// <summary>
    /// Identifies the private role before it enters normal Editor composition.
    /// </summary>
    public const string ARGUMENT = "--script-execution-worker";

    internal const string PIPE_VARIABLE = "INNO_SCRIPT_EXECUTION_PIPE";
    internal const string SECRET_VARIABLE = "INNO_SCRIPT_EXECUTION_SECRET";
    internal const string RECOVERY_SUFFIX = "-recovery";
    internal const PipeOptions PIPE_OPTIONS = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    internal static readonly TimeSpan STARTUP_TIMEOUT = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Serves the private role on the calling thread after authenticating its launching Editor.
    /// </summary>
    /// <param name="productBuildID">
    /// The build identity of this installed product entry.
    /// </param>
    /// <param name="serve">
    /// The caller-thread callback that receives the identity, control channel, independent recovery channel and cancellation.
    /// Both authenticated connections belong to this generation and close after the callback returns.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup and worker service.
    /// </param>
    public void Run(
        Guid productBuildID,
        Action<ScriptExecutionIdentity, ScriptExecutionChannel, ScriptExecutionChannel, CancellationToken> serve,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(serve);
        var (pipe, recoveryPipe, identity) = ConnectAsync(productBuildID, cancellationToken).GetAwaiter().GetResult();
        using (pipe)
        using (recoveryPipe)
        {
            serve(
                identity,
                new ScriptExecutionChannel(pipe, pipe),
                new ScriptExecutionChannel(recoveryPipe, recoveryPipe),
                cancellationToken
            );
        }
    }

    /// <summary>
    /// Loads the project's verified assembly modules over an authenticated worker connection.
    /// </summary>
    /// <param name="channel">
    /// The channel authenticated by <see cref="Run"/>.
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
    /// Cancels verification and loading of the compiled generation.
    /// </param>
    /// <returns>
    /// The verified runtime content pack path and SHA-256 identity, or null for a generation without deployed assets.
    /// </returns>
    public (string path, string fingerprint)? LoadCompilation(
        ScriptExecutionChannel channel,
        string projectDirectory,
        ModuleHost modules,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(createModuleSource);
        ScriptExecutionGeneration generation = ScriptExecutionGeneration.ReceiveAsync(channel, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string directory = ScriptExecutionArtifacts.VerifyAsync(projectDirectory, generation, cancellationToken)
            .GetAwaiter()
            .GetResult();
        IModuleSource[] sources = generation.modules.Select(module => createModuleSource(module, directory)).ToArray();
        if (sources.Length != 0)
        {
            using AssemblyReloadSession load = modules.BeginReload(sources);
            load.Activate();
            load.Complete();
        }
        ScriptExecutionGeneration.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
        return generation.contentPack is string file ? (Path.Combine(directory, file), generation.artifacts[file]) : null;
    }

    private static async Task<(NamedPipeClientStream pipe, NamedPipeClientStream recovery, ScriptExecutionIdentity identity)> ConnectAsync(
        Guid productBuildID,
        CancellationToken cancellationToken
    ) {
        string? pipeName = Environment.GetEnvironmentVariable(PIPE_VARIABLE);
        string? encoded = Environment.GetEnvironmentVariable(SECRET_VARIABLE);
        Environment.SetEnvironmentVariable(PIPE_VARIABLE, null);
        Environment.SetEnvironmentVariable(SECRET_VARIABLE, null);
        int size = HMACSHA256.HashSizeInBytes;
        var secret = new byte[2 * size];
        if (!Guid.TryParseExact(pipeName, "N", out _)
            || encoded?.Length != secret.Length * 2
            || Convert.FromHexString(encoded, secret, out _, out _) != OperationStatus.Done
        ) {
            CryptographicOperations.ZeroMemory(secret);
            throw new InvalidDataException("Script execution requires a private launch from the Editor.");
        }
        var pipe = new NamedPipeClientStream(".", pipeName!, PipeDirection.InOut, PIPE_OPTIONS);
        NamedPipeClientStream? recovery = null;
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(STARTUP_TIMEOUT);
            await pipe.ConnectAsync(startup.Token).ConfigureAwait(false);
            var handshake = new ScriptExecutionHandshake();
            ScriptExecutionIdentity identity = await handshake.AcceptAsync(
                new ScriptExecutionChannel(pipe, pipe),
                productBuildID,
                secret.AsMemory(0, size),
                startup.Token
            ).ConfigureAwait(false);
            recovery = new NamedPipeClientStream(".", pipeName + RECOVERY_SUFFIX, PipeDirection.InOut, PIPE_OPTIONS);
            await recovery.ConnectAsync(startup.Token).ConfigureAwait(false);
            ScriptExecutionIdentity peer = await handshake.AcceptAsync(
                new ScriptExecutionChannel(recovery, recovery),
                productBuildID,
                secret.AsMemory(size),
                startup.Token
            ).ConfigureAwait(false);
            if (peer != identity)
            {
                throw new InvalidDataException("The recovery connection belongs to a different worker generation.");
            }
            return (pipe, recovery, identity);
        }
        catch
        {
            recovery?.Dispose();
            pipe.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
