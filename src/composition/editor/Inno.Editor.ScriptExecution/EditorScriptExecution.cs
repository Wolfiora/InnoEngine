using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Runtime;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Composes the shipped Editor entry's headless script execution role.
/// </summary>
public static class EditorScriptExecution
{
    /// <summary>
    /// Gets the private argument that selects this role before any desktop initialization.
    /// </summary>
    public const string WORKER_ARGUMENT = ScriptExecutionWorker.ARGUMENT;

    /// <summary>
    /// Serves a single generation of the launch-selected project using the shipped Editor's engine contracts.
    /// </summary>
    /// <param name="productBuildID">
    /// The shipped Editor entry's build identity.
    /// </param>
    /// <param name="projectDirectory">
    /// The project directory selected by the launching Editor.
    /// </param>
    /// <param name="createHost">
    /// Creates the worker-local engine host and catalog participants.
    /// </param>
    /// <param name="createModuleSource">
    /// Binds module declarations to artifacts in the verified directory.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the private worker role.
    /// </param>
    /// <returns>
    /// Completion after the worker's connection and module owner close.
    /// </returns>
    public static Task RunAsync(
        Guid productBuildID,
        string projectDirectory,
        Func<EngineHost> createHost,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(createHost);
        return ScriptExecutionWorker.RunAsync(productBuildID, ServeAsync, cancellationToken);

        async Task ServeAsync(
            ScriptExecutionIdentity _,
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            using EngineHost host = createHost();
            await ScriptExecutionWorker.LoadCompilationAsync(
                channel,
                projectDirectory,
                host.modules,
                createModuleSource,
                cancellationToken
            ).ConfigureAwait(false);
            ScriptExecutionSceneSet? sceneSet = await ScriptExecutionSceneSet.ReceiveAsync(channel, cancellationToken)
                .ConfigureAwait(false);
            if (sceneSet is null)
            {
                return;
            }
            using RuntimeSession world = host.CreateSession(new RuntimeSessionOptions { kind = RuntimeSessionKind.Play });
            using IDisposable suspension = world.scenes.SuspendLifecycle();
            world.RestoreSceneSet(sceneSet.scenes, sceneSet.activeSceneID, SerializationContext.empty.With(world.references));
            await ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).ConfigureAwait(false);
            if (await channel.ReadAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new InvalidDataException("The script execution worker received an unsupported command.");
            }
        }
    }
}
