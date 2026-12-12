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
    /// Serves the private role on the calling thread after authenticating its launching Editor.
    /// </summary>
    /// <param name="productBuildID">
    /// The build identity of this installed product entry.
    /// </param>
    /// <param name="serve">
    /// The caller-thread callback that owns runtime creation, execution and teardown.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup and worker service.
    /// </param>
    public static void Run(
        Guid productBuildID,
        Action<ScriptExecutionIdentity, ScriptExecutionChannel, CancellationToken> serve,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(serve);
        var (pipe, identity, channel) = ConnectAsync(productBuildID, cancellationToken).GetAwaiter().GetResult();
        using (pipe)
        {
            serve(identity, channel, cancellationToken);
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
    public static (string path, string fingerprint)? LoadCompilation(
        ScriptExecutionChannel channel,
        string projectDirectory,
        ModuleHost modules,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(createModuleSource);
        ScriptExecutionGeneration generation = ScriptExecutionGeneration
            .ReceiveAsync(channel, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string directory = ScriptExecutionArtifacts
            .VerifyAsync(projectDirectory, generation, cancellationToken)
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

    private static async Task<(NamedPipeClientStream pipe, ScriptExecutionIdentity identity, ScriptExecutionChannel channel)> ConnectAsync(
        Guid productBuildID,
        CancellationToken cancellationToken
    ) {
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
        var pipe = new NamedPipeClientStream(".", pipeName!, PipeDirection.InOut, PIPE_OPTIONS);
        var channel = new ScriptExecutionChannel(pipe, pipe);
        try
        {
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(STARTUP_TIMEOUT);
            await pipe.ConnectAsync(startup.Token).ConfigureAwait(false);
            ScriptExecutionIdentity identity = await ScriptExecutionHandshake.AcceptAsync(
                channel,
                productBuildID,
                secret,
                startup.Token
            ).ConfigureAwait(false);
            return (pipe, identity, channel);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
