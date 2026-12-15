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
internal sealed class EditorTestModule : EditorModule
{
    private readonly AssetSerializationContext m_serializationContext = new();
    private readonly AssetExecutionContext m_assetExecutionContext = new();
    private TypeCatalog m_types = null!;
    private IEditorSceneWorkspace m_scenes = null!;
    private IEditorInteractionHost m_interactions = null!;
    private AssetPipeline m_assets = null!;
    private SerializationRegistry m_serialization = null!;
    private ScriptAuthoringSession m_authoring = null!;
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
            if (m_generation == Guid.Empty || m_version != m_types.current.version || changed)
            {
                m_generation = Guid.NewGuid();
                m_version = m_types.current.version;
                m_published = published is null ? null : new WeakReference<ScriptCompilationResult>(published);
            }
            return m_generation;
        }
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_types = context.services.Get<TypeCatalog>();
        m_scenes = context.modules.Get<IEditorSceneWorkspace>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
        m_assets = context.services.Get<AssetPipeline>();
        m_serialization = context.services.Get<SerializationRegistry>();
        m_authoring = context.services.Get<ScriptAuthoringSession>();
    }

    internal EditorTestSnapshot[] Discover()
    {
        using var session = new ProjectTestSession(m_authoring.CreateProjectTestClient(), generation, CancellationToken.None);
        var local = new ProjectTestCatalog();
        return Discover(session, local).Select(static item => item.test.snapshot).ToArray();
    }

    internal (int discovered, int matched, IReadOnlyList<EditorTestResult> results) Run(
        string filter,
        CancellationToken cancellationToken
    ) {
        using var session = new ProjectTestSession(m_authoring.CreateProjectTestClient(), generation, cancellationToken);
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
            m_interactions.eventJournal.Append(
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
        => m_interactions.TryGetModule(out IEditorLiveCompilation? scripts) ? scripts?.authoringCompilation : null;

    private (ProjectTestDescriptor test, bool remote)[] Discover(
        ProjectTestSession session,
        ProjectTestCatalog local
    ) {
        ProjectTestDescriptor[] builtins = local.Discover(m_types.current, generation);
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
            GameScene source = m_scenes.scenes.FirstOrDefault(scene => snapshot.scene.Length == 0 || scene.name == snapshot.scene)
                               ?? throw new InvalidOperationException($"No open scene is named '{snapshot.scene}'.");
            if (!m_interactions.TryGetModule(out IEditorPlayTestScope? scope) || scope is null)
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
            ScopedAssetLookup fixtures = m_assets.ForScope(AssetDeploymentScope.Tests);
            var owner = new ProjectTestOwner(
                snapshot.generation,
                this,
                m_interactions,
                m_types,
                m_serialization,
                fixtures,
                world,
                cancellationToken
            );
            GameScene[] selected = world is null ? m_scenes.scenes.ToArray() : [world.scene];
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
                    selected.Select(scene => m_serialization.Serialize(scene, context)).ToArray(),
                    (world?.scene ?? m_scenes.activeScene)?.identity.persistentID,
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
