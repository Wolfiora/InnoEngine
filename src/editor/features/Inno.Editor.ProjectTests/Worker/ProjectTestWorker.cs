using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Owns discovery and execution of one verified script generation in an authenticated project test process.
/// </summary>
public sealed class ProjectTestWorker
{
    private readonly AssetSerializationContext m_serializationContext = new();

    /// <summary>
    /// Serves the private project test channel until the launcher disconnects.
    /// </summary>
    /// <param name="directory">
    /// Project root selected by the launcher.
    /// </param>
    /// <param name="host">
    /// The private engine that owns all test assemblies.
    /// </param>
    /// <param name="loader">
    /// Platform factory for verified module sources.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the worker and active test.
    /// </param>
    public void Run(
        string directory,
        EngineHost host,
        ScriptTestLoader loader,
        CancellationToken cancellationToken
    ) {
        var server = new ScriptRoleServer(ScriptWorkerRole.ProjectTests, directory);
        var catalog = new ProjectTestCatalog();
        ProjectTestDescriptor[]? tests = null;
        Guid generation = Guid.Empty;
        long revision = 0;
        server.RunInteractiveAsync(HandleAsync, cancellationToken).GetAwaiter().GetResult();

        async Task<byte[]> HandleAsync(
            long requestRevision,
            byte[] payload,
            Func<byte[], Task<byte[]>> exchange,
            CancellationToken cancellationToken
        ) {
            if (tests is null)
            {
                revision = requestRevision;
                TypeCacheSnapshot builtins = host.types.current;
                generation = await loader.ActivateAsync(directory, payload, cancellationToken).ConfigureAwait(false);
                tests = catalog.Discover(host.types.current, generation, builtins);
                return JsonSerializer.SerializeToUtf8Bytes(new ProjectTestMessage(generation, tests: tests));
            }
            ProjectTestInvocation invocation = JsonSerializer.Deserialize<ProjectTestInvocation>(payload)
                                               ?? throw new InvalidDataException("Missing project test invocation.");
            if (invocation.generation != generation || requestRevision != revision)
            {
                throw new InvalidDataException("Stale project test invocation.");
            }
            ProjectTestDescriptor test = tests.Single(candidate => candidate.snapshot.id == invocation.id);
            if (test.declarationFailure is not null)
            {
                throw new InvalidDataException(test.declarationFailure);
            }
            using var channel = new ProjectTestChannel(generation, exchange);
            Stopwatch watch = Stopwatch.StartNew();
            EditorTestResult result;
            try
            {
                long frames = Execute(host, catalog, test, invocation, channel);
                result = new EditorTestResult(invocation.id, true, string.Empty, string.Empty, frames, watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                result = new EditorTestResult(
                    invocation.id,
                    false,
                    failure.Message,
                    failure.StackTrace ?? string.Empty,
                    0,
                    watch.Elapsed.TotalMilliseconds
                );
            }
            return JsonSerializer.SerializeToUtf8Bytes(new ProjectTestMessage(generation, result: result));
        }
    }

    private long Execute(
        EngineHost host,
        ProjectTestCatalog catalog,
        ProjectTestDescriptor test,
        ProjectTestInvocation invocation,
        ProjectTestChannel channel
    ) {
        bool play = test.snapshot.kind == "Play";
        using var assets = new ProjectTestAssets(host.types.current, host.serialization, channel);
        using RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            kind = play ? RuntimeSessionKind.Preview : RuntimeSessionKind.Edit,
            applicationID = "inno.editor.project-tests",
            randomSeed = test.seed,
            assetLookup = assets,
            referenceResolvers = [assets]
        });
        using IDisposable execution = session.EnterExecutionScope();
        using IDisposable suspension = session.scenes.SuspendLifecycle();
        SerializationContext context = m_serializationContext.Create(assets);
        foreach (byte[] bytes in invocation.scenes)
        {
            GameScene scene = host.serialization.Deserialize<GameScene>(bytes, context);
            session.scenes.LoadSceneAdditive(scene);
        }
        if (invocation.activeScene is Guid active)
        {
            session.scenes.SetActiveScene(session.scenes.loadedScenes.Single(scene => scene.identity.persistentID == active));
        }
        if (play)
        {
            var world = new ProjectTestWorld(session.scenes, host.serialization, context, invocation.outputGeneration, channel);
            return catalog.Execute(invocation.id, null, new PlayTestContext(world));
        }
        var edit = new EditorTestContext(invocation.generation, session.scenes.loadedScenes, channel.Send);
        return catalog.Execute(invocation.id, edit, null);
    }
}
