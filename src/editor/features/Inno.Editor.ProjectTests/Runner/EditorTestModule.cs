using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.ProjectTests;

[EditorModule("project-tests", order = 230)]
internal sealed class EditorTestModule(
    TypeCatalog types,
    IEditorSceneWorkspace scenes,
    IEditorInteractionHost interactions,
    AssetPipeline assets,
    SerializationRegistry serialization,
    ScriptAuthoringSession authoring
) : EditorModule
{
    private readonly AssetSerializationContext m_serializationContext = new();
    private readonly AssetExecutionContext m_assetExecutionContext = new();
    private Guid m_generation;
    private long m_version;
    private WeakReference<ScriptCompilationResult>? m_published;
    private EditorTestResult[] m_results = [];

    internal IReadOnlyList<EditorTestResult> results => m_results;

    internal Guid generation
    {
        get
        {
            ScriptCompilationResult? published = compilation;
            bool changed = m_published is null
                           ? published is not null
                           : !m_published.TryGetTarget(out ScriptCompilationResult? previous) || previous != published;
            if (m_generation == Guid.Empty || m_version != types.current.version || changed)
            {
                m_generation = Guid.NewGuid();
                m_version = types.current.version;
                m_published = published is null ? null : new WeakReference<ScriptCompilationResult>(published);
            }
            return m_generation;
        }
    }

    internal EditorTestSnapshot[] Discover()
    {
        using var session = new ProjectTestSession(authoring.CreateProjectTestClient(), generation, CancellationToken.None);
        var local = new ProjectTestCatalog();
        return Discover(session, local).Select(static item => item.test.snapshot).ToArray();
    }

    internal (int discovered, int matched, IReadOnlyList<EditorTestResult> results) Run(
        string filter,
        CancellationToken cancellationToken
    ) {
        using var session = new ProjectTestSession(authoring.CreateProjectTestClient(), generation, cancellationToken);
        var local = new ProjectTestCatalog();
        (ProjectTestDescriptor test, bool remote)[] discovered = Discover(session, local);
        List<EditorTestResult> results = [];
        foreach ((ProjectTestDescriptor test, bool remote) in discovered)
        {
            if (!test.snapshot.id.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            EditorTestResult result = Run(test, remote ? session : null, local, cancellationToken);
            results.Add(result);
            interactions.eventJournal.Append(
                "test",
                test.snapshot.id,
                result.passed ? "Passed" : "Failed",
                new Dictionary<string, string> { ["message"] = result.message }
            );
        }
        m_results = [.. results];
        return (discovered.Length, results.Count, m_results);
    }

    private ScriptCompilationResult? compilation
        => interactions.TryGetModule(out IEditorLiveCompilation? scripts) ? scripts?.authoringCompilation : null;

    private (ProjectTestDescriptor test, bool remote)[] Discover(
        ProjectTestSession session,
        ProjectTestCatalog local
    ) {
        ProjectTestDescriptor[] builtins = local.Discover(types.current, generation);
        ProjectTestDescriptor[] project = compilation is { moduleDeployments.Count: > 0 } published
                                          ? session.Discover(published)
                                          : [];
        return builtins.Select(static test => (test, remote: false))
            .Concat(project.Select(static test => (test, remote: true)))
            .OrderBy(static item => item.test.snapshot.id, StringComparer.Ordinal)
            .ToArray();
    }

    private EditorTestResult Run(
        ProjectTestDescriptor test,
        ProjectTestSession? session,
        ProjectTestCatalog local,
        CancellationToken cancellationToken
    ) {
        Stopwatch watch = Stopwatch.StartNew();
        EditorTestSnapshot snapshot = test.snapshot;
        if (test.declarationFailure is { } failure)
        {
            return new EditorTestResult(snapshot.id, false, failure, string.Empty, 0, watch.Elapsed.TotalMilliseconds);
        }
        try
        {
            if (snapshot.generation != generation)
            {
                throw new InvalidOperationException("The test catalog changed during the run.");
            }
            if (snapshot.kind == "Editor")
            {
                return Execute(null);
            }
            GameScene source = scenes.scenes.FirstOrDefault(scene => snapshot.scene.Length == 0 || scene.name == snapshot.scene)
                               ?? throw new InvalidOperationException($"No open scene is named '{snapshot.scene}'.");
            if (!interactions.TryGetModule(out IEditorPlayTestScope? scope) || scope is null)
            {
                throw new InvalidOperationException("This Editor host does not provide scoped Play tests.");
            }
            EditorTestResult? result = null;
            scope.Run(source, test.seed, world => result = Execute(world), cancellationToken);
            return result ?? throw new InvalidOperationException("The preview did not invoke its test.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new EditorTestResult(
                snapshot.id,
                false,
                exception.Message,
                exception.StackTrace ?? string.Empty,
                0,
                watch.Elapsed.TotalMilliseconds
            );
        }

        EditorTestResult Execute(IEditorPlayTestWorld? world)
        {
            ScopedAssetLookup fixtures = assets.ForScope(AssetDeploymentScope.Tests);
            var owner = new ProjectTestOwner(
                snapshot.generation,
                this,
                interactions,
                types,
                serialization,
                fixtures,
                world,
                cancellationToken
            );
            GameScene[] selected = world is null ? scenes.scenes.ToArray() : [world.scene];
            if (world is null)
            {
                owner.CaptureTargets(selected);
            }
            if (session is not null)
            {
                SerializationContext context = m_serializationContext.Create(fixtures);
                var request = new ProjectTestInvocation(
                    snapshot.generation,
                    snapshot.id,
                    selected.Select(scene => serialization.Serialize(scene, context)).ToArray(),
                    (world?.scene ?? scenes.activeScene)?.identity.persistentID,
                    world?.outputGeneration ?? 0
                );
                return session.Run(request, owner);
            }
            using IDisposable assetScope = m_assetExecutionContext.EnterScope(fixtures);
            long frames = local.Execute(
                snapshot.id,
                world is null ? new EditorTestContext(snapshot.generation, selected, owner.Apply) : null,
                world is null ? null : new PlayTestContext(world)
            );
            return new EditorTestResult(snapshot.id, true, string.Empty, string.Empty, frames, watch.Elapsed.TotalMilliseconds);
        }
    }
}
