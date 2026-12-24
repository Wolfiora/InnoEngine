using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.References;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Runtime.Tests;

public sealed class RuntimeSessionTests : IDisposable
{
    private readonly string m_root = Path.Combine(
        Path.GetTempPath(),
        "InnoRuntimeSessionTests",
        Guid.NewGuid().ToString("N")
    );

    [Fact]
    public void OutOfOrderCloseIsRetryableAndSessionRetirementRevokesFacades()
    {
        using EngineHost host = CreateHost("Scopes");
        using RuntimeSession first = host.CreateSession(CreateOptions("first", RuntimeSessionKind.Play));
        using RuntimeSession second = host.CreateSession(CreateOptions("second", RuntimeSessionKind.Play));
        first.Tick(0.01f);
        using IDisposable outer = first.EnterExecutionScope();
        GameScene scene = World.LoadNewScene("First");
        using IDisposable inner = second.EnterExecutionScope();
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Equal(0, Time.frameCount);
        Assert.Empty(World.loadedScenes);
        Assert.Same(second.identities, IdentityAllocator.current);
        Assert.Equal(second.sessionID, LogSessionContext.current);

        inner.Dispose();
        Assert.Equal(1, Time.frameCount);
        Assert.Same(scene, Assert.Single(World.loadedScenes));
        Assert.Same(first.identities, IdentityAllocator.current);
        Assert.Equal(first.sessionID, LogSessionContext.current);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Time.frameCount);
        Assert.Throws<ObjectDisposedException>(() => Random.value);
        Assert.Throws<ObjectDisposedException>(() => Random.insideUnitCircle);
        Assert.Throws<ObjectDisposedException>(() => SessionCoroutines.StopAll(this));
        Assert.Throws<ObjectDisposedException>(() => SessionSnapshots.Serialize(new GamePresentationSettings()));
        Assert.Throws<ObjectDisposedException>(() => World.loadedScenes);
        Assert.Throws<ObjectDisposedException>(() => Log.Info("retired"));
        Assert.Throws<ObjectDisposedException>(() => Diagnostics.Clear("retired"));
        Assert.Throws<ObjectDisposedException>(() => IdentityAllocator.current);
        outer.Dispose();
        Assert.Throws<InvalidOperationException>(() => Time.frameCount);
        Assert.Throws<InvalidOperationException>(() => SessionCoroutines.StopAll(this));
        Assert.Throws<InvalidOperationException>(() => SessionSnapshots.Serialize(new GamePresentationSettings()));
        Assert.Throws<InvalidOperationException>(() => World.loadedScenes);
        Assert.Throws<InvalidOperationException>(() => Log.Info("unbound"));
    }

    [Fact]
    public void ReopeningTheSameProjectReleasesHostSubscriptionsAndSessionSinks()
    {
        var firstSink = new ProjectSink();
        var nextSink = new ProjectSink();
        using (EngineHost host = CreateHost("Project"))
        {
            using RuntimeSession first = Open(host, firstSink);
            using IDisposable scope = first.EnterExecutionScope();
            Log.Info("first");
            host.logs.Flush();
            Diagnostics.Set("build", Diagnostic.Error("FAIL", "Project build failed."));
            Assert.Single(host.diagnostics.Capture());
        }

        Assert.True(firstSink.disposed);
        using EngineHost reopened = CreateHost("Project");
        using RuntimeSession next = Open(reopened, nextSink);
        using IDisposable current = next.EnterExecutionScope();
        Assert.Empty(reopened.diagnostics.Capture());
        Log.Info("second");
        reopened.logs.Flush();
        Assert.Contains("first", firstSink.messages);
        Assert.DoesNotContain("second", firstSink.messages);
        Assert.Contains("second", nextSink.messages);
        Assert.DoesNotContain("first", nextSink.messages);

        RuntimeSession Open(
            EngineHost owner,
            ProjectSink sink
        ) => owner.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            applicationID = "same.project",
            createLogSink = _ => sink,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread
        });
    }

    [Fact]
    public void SimulationHandoffPreservesPauseAndTheRemainderOfTheFixedStep()
    {
        using EngineHost host = CreateHost("SimulationHandoff");
        using RuntimeSession source = host.CreateSession(new RuntimeSessionOptions { kind = RuntimeSessionKind.Play });
        using RuntimeSession candidate = host.CreateSession(new RuntimeSessionOptions { kind = RuntimeSessionKind.Play });
        source.timeScale = 0.5f;
        source.Tick(0.02f);
        source.isPaused = true;
        byte[] state = source.CaptureSimulationState();
        candidate.RestoreSimulationState(state);
        Assert.Equal(state, candidate.CaptureSimulationState());
        Assert.Throws<InvalidDataException>(() => candidate.RestoreSimulationState(state.AsSpan(1)));
        Assert.Equal(state, candidate.CaptureSimulationState());

        candidate.Tick(0.02f);
        using (candidate.EnterExecutionScope())
        {
            Assert.True(Time.isPaused);
            Assert.Equal(2L, Time.frameCount);
            Assert.Equal(0.01f, Time.time);
            Assert.Equal(0.04f, Time.unscaledTime);
            Assert.Equal(0f, Time.fixedTime);
        }
        Assert.Throws<InvalidOperationException>(() => candidate.RestoreSimulationState(state));
        candidate.isPaused = false;
        candidate.Tick(0.02f);
        using (candidate.EnterExecutionScope())
        {
            Assert.Equal(candidate.options.fixedDeltaTime, Time.fixedTime);
        }
    }

    [Fact]
    public void MultipleHostsAndSessionsKeepSceneAndTimeStateIsolated()
    {
        using EngineHost firstHost = CreateHost("First");
        using EngineHost secondHost = CreateHost("Second");
        using RuntimeSession first = firstHost.CreateSession(CreateOptions("first", RuntimeSessionKind.Play));
        using RuntimeSession second = secondHost.CreateSession(CreateOptions("second", RuntimeSessionKind.Play));

        using (first.EnterExecutionScope())
        {
            _ = World.LoadNewScene("First Scene");
        }
        using (second.EnterExecutionScope())
        {
            _ = World.LoadNewScene("Second Scene");
        }

        first.Tick(0.02f);
        second.Tick(0.04f);

        using (first.EnterExecutionScope())
        {
            Assert.Equal("First Scene", Assert.Single(World.loadedScenes).name);
            Assert.Equal(0.02f, Time.time);
            Assert.Equal(0.02f, Time.deltaTime);
        }
        using (second.EnterExecutionScope())
        {
            Assert.Equal("Second Scene", Assert.Single(World.loadedScenes).name);
            Assert.Equal(0.04f, Time.time);
            Assert.Equal(0.04f, Time.deltaTime);
        }
    }

    [Fact]
    public void SceneLoadingRejectsForeignCandidatesBeforeChangingEitherSession()
    {
        using EngineHost host = CreateHost("SceneOwnership");
        using RuntimeSession first = host.CreateSession(CreateOptions("first", RuntimeSessionKind.Play));
        using RuntimeSession second = host.CreateSession(CreateOptions("second", RuntimeSessionKind.Play));
        GameScene firstScene;
        GameScene foreign;
        GameObject firstObject;
        using (first.EnterExecutionScope())
        {
            firstScene = World.LoadNewScene("First");
            firstObject = firstScene.CreateObject("First object");
            foreign = new GameScene("Detached foreign scene");
        }

        using (second.EnterExecutionScope())
        {
            GameScene secondScene = World.LoadNewScene("Second");
            Assert.Throws<InvalidOperationException>(() => World.LoadScene(firstScene));
            Assert.Throws<InvalidOperationException>(() => World.LoadScene(foreign));
            Assert.Throws<InvalidOperationException>(() => World.LoadSceneAdditive(foreign));
            Assert.Throws<InvalidOperationException>(() => firstScene.CreateObject());
            Assert.Throws<InvalidOperationException>(() => firstScene.DestroyObject(firstObject));
            Assert.Same(secondScene, Assert.Single(World.loadedScenes));
            Assert.Throws<InvalidOperationException>(
                () => second.scenes.MoveGameObjectToScene(secondScene.CreateObject(), firstScene)
            );
        }

        using (first.EnterExecutionScope())
        {
            World.LoadSceneAdditive(foreign, makeActive: false);
            Assert.Equal([firstScene, foreign], World.loadedScenes);
            Assert.Same(firstScene, World.activeScene);
            Assert.Same(firstObject, Assert.Single(firstScene.GetObjects()));
        }
    }

    [Fact]
    public void PlayCapturePreservesPreviousBytesAndRechecksMutationsAfterBudgetFailure()
    {
        using EngineHost host = CreateHost("Checkpoints");
        using RuntimeSession session = host.CreateSession(CreateOptions("capture", RuntimeSessionKind.Play));
        using IDisposable scope = session.EnterExecutionScope();
        var scene = new GameScene("Order");
        session.scenes.LoadSceneAdditive(scene);
        GameObject parent = scene.CreateObject("Parent");
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        first.transform.SetParent(parent.transform);
        second.transform.SetParent(parent.transform);
        ReadOnlyMemory<byte> before = session.CaptureSceneSet(1, int.MaxValue).payloads[0];
        byte[] original = before.ToArray();
        RuntimeSceneSnapshot frozen = session.CaptureSceneSnapshot(1);

        second.transform.localPosition = new(1, 2, 3);
        second.transform.localScale = new(3, 2, 1);
        second.name = "Moved twice";
        first.tag = "Edge";
        RuntimeSceneSnapshot moving = session.CaptureSceneSnapshot(1);
        byte[] expected = host.serialization.Serialize(scene, SerializationContext.empty);
        second.transform.localPosition = new(4, 5, 6);
        Assert.Equal(expected, moving.Encode(int.MaxValue)[0].ToArray());

        second.transform.SetSiblingIndex(0);
        first.name = "Renamed after the first checkpoint";
        Assert.Throws<InvalidDataException>(() => session.CaptureSceneSet(1, original.Length));
        ReadOnlyMemory<byte> after = session.CaptureSceneSet(1, int.MaxValue).payloads[0];

        Assert.Equal(original, before.ToArray());
        Assert.Equal(original, frozen.Encode(original.Length)[0].ToArray());
        Assert.Equal(host.serialization.Serialize(scene, SerializationContext.empty), after.ToArray());
    }

    [Fact]
    public void DetachedSceneSetRestoresOrderAndActiveIdentityAfterPartialFailure()
    {
        using EngineHost sourceHost = CreateHost("Source");
        using EngineHost destinationHost = CreateHost("Destination");
        using RuntimeSession source = sourceHost.CreateSession(CreateOptions("source", RuntimeSessionKind.Edit));
        using RuntimeSession destination = destinationHost.CreateSession(CreateOptions("destination", RuntimeSessionKind.Play));
        SerializationContext context = SerializationContext.empty;
        Guid activeID;
        ReadOnlyMemory<byte> firstPayload;
        ReadOnlyMemory<byte> secondPayload;
        using (source.EnterExecutionScope())
        {
            var first = new GameScene("First");
            var second = new GameScene("Second");
            source.scenes.LoadSceneAdditive(first, makeActive: false);
            source.scenes.LoadSceneAdditive(second);
            activeID = second.identity.persistentID;
            firstPayload = sourceHost.serialization.Serialize(first, context);
            secondPayload = sourceHost.serialization.Serialize(second, context);
        }

        Assert.Throws<InvalidDataException>(
            () => destination.RestoreSceneSet([firstPayload, ReadOnlyMemory<byte>.Empty], activeID, context)
        );
        Assert.Empty(destination.scenes.loadedScenes);
        Assert.Null(destination.scenes.activeScene);
        Assert.Throws<InvalidDataException>(() => destination.RestoreSceneSet([firstPayload], activeID, context));
        Assert.Empty(destination.scenes.loadedScenes);

        destination.RestoreSceneSet([firstPayload, secondPayload], activeID, context);

        Assert.Collection(
            destination.scenes.loadedScenes,
            scene => Assert.Equal("First", scene.name),
            scene => Assert.Equal("Second", scene.name)
        );
        Assert.Equal(activeID, destination.scenes.activeScene?.identity.persistentID);
        Assert.Throws<InvalidDataException>(() => destination.CaptureSceneSet(maximumScenes: 1, maximumBytes: int.MaxValue));
        int byteLimit = firstPayload.Length + secondPayload.Length;
        Assert.Throws<InvalidDataException>(() => destination.CaptureSceneSet(maximumScenes: 2, maximumBytes: byteLimit - 1));
        (Guid? capturedActive, IReadOnlyList<ReadOnlyMemory<byte>> captured) = destination.CaptureSceneSet(
            maximumScenes: 2,
            maximumBytes: byteLimit
        );
        Assert.Equal(activeID, capturedActive);
        Assert.Equal(firstPayload.ToArray(), captured[0].ToArray());
        Assert.Equal(secondPayload.ToArray(), captured[1].ToArray());

        using RuntimeSession candidate = destinationHost.CreateSession(CreateOptions("candidate", RuntimeSessionKind.Play));
        using RuntimeScenePreparation preparation = candidate.BeginScenePreparation();
        Assert.Throws<InvalidOperationException>(() => candidate.BeginScenePreparation());
        Assert.Throws<InvalidOperationException>(() => candidate.Tick(0.02f));
        preparation.Restore(captured, capturedActive);
        GameScene original = candidate.scenes.loadedScenes[0];
        GameScene retained = candidate.scenes.loadedScenes[1];
        Guid firstID = original.identity.persistentID;
        preparation.Restore(captured, firstID);
        Assert.Same(original, candidate.scenes.activeScene);
        Assert.Same(retained, candidate.scenes.loadedScenes[1]);
        using (source.EnterExecutionScope())
        {
            GameScene first = source.scenes.loadedScenes[0];
            first.name = "Updated";
            firstPayload = sourceHost.serialization.Serialize(first, context);
        }
        preparation.Restore([firstPayload, captured[1]], activeID);
        Assert.True(original.isDestroyed);
        Assert.Equal("Updated", candidate.scenes.loadedScenes[0].name);
        Assert.Equal(firstID, candidate.scenes.loadedScenes[0].identity.persistentID);
        Assert.Same(retained, candidate.scenes.loadedScenes[1]);
        Assert.Same(retained, candidate.scenes.activeScene);
        Assert.Throws<InvalidDataException>(() => preparation.Restore([ReadOnlyMemory<byte>.Empty, captured[1]], activeID));
        Assert.Empty(candidate.scenes.loadedScenes);
        Assert.True(retained.isDestroyed);
        Assert.Equal(2, destination.scenes.loadedScenes.Count);
    }

    [Fact]
    public void ScriptFacadesRejectCallsOutsideAnActiveSession()
    {
        Assert.Throws<InvalidOperationException>(() => _ = World.loadedScenes);
        Assert.Throws<InvalidOperationException>(() => _ = Time.deltaTime);
    }

    [Fact]
    public void SessionCoroutineRetiresWithItsSceneScopeBeforeSessionShutdown()
    {
        using EngineHost host = CreateHost("Coroutine");
        using RuntimeSession first = host.CreateSession(CreateOptions("first", RuntimeSessionKind.Play));
        using RuntimeSession second = host.CreateSession(CreateOptions("second", RuntimeSessionKind.Play));
        bool retired = false;
        using (first.EnterExecutionScope())
        {
            World.LoadNewScene("Owner");
            SessionCoroutines.Start(this, Routine());
        }
        second.Tick(0.02f);
        first.Tick(0.02f);
        using (second.EnterExecutionScope())
        {
            SessionCoroutines.StopAll(this);
        }
        Assert.False(retired);

        first.Dispose();

        Assert.True(retired);

        IEnumerator Routine()
        {
            try
            {
                while (true)
                {
                    yield return null;
                }
            }
            finally
            {
                Assert.Equal("Owner", Assert.Single(World.loadedScenes).name);
                retired = true;
            }
        }
    }

    [Fact]
    public void TimeSeparatesScaledUnscaledAndPausedProgress()
    {
        using EngineHost host = CreateHost("Time");
        using RuntimeSession session = host.CreateSession(CreateOptions("time", RuntimeSessionKind.Play));

        session.Tick(0.1f);
        session.timeScale = 0.5f;
        session.Tick(0.1f);
        session.isPaused = true;
        session.Tick(0.1f);

        using IDisposable scope = session.EnterExecutionScope();
        Assert.Equal(0.15f, Time.time, precision: 5);
        Assert.Equal(0.3f, Time.unscaledTime, precision: 5);
        Assert.Equal(0f, Time.deltaTime);
        Assert.Equal(0.1f, Time.unscaledDeltaTime, precision: 5);
        Assert.Equal(0.5f, Time.timeScale);
        Assert.True(Time.isPaused);
        Assert.Equal(3, Time.frameCount);
    }

    [Fact]
    public void RuntimeModulesFollowDependenciesAndReleaseInReverseOrder()
    {
        using EngineHost host = CreateHost("Features");
        List<string> events = [];
        RuntimeSessionOptions baseline = CreateOptions("features", RuntimeSessionKind.Play);
        var options = new RuntimeSessionOptions
        {
            kind = baseline.kind,
            applicationID = baseline.applicationID,
            createLogSink = baseline.createLogSink,
            fixedDeltaTime = baseline.fixedDeltaTime,
            jobExecutionMode = baseline.jobExecutionMode,
            createServices = _ => [RuntimeModuleFactory.For<FirstProbe>(), RuntimeModuleFactory.For<SecondProbe>(), events]
        };
        RuntimeSession session = host.CreateSession(options);

        session.Tick(0.01f);
        session.Dispose();

        Assert.Equal(
            [
                "attach:tests.first",
                "attach:tests.second",
                "begin:tests.first",
                "begin:tests.second",
                "update:tests.first",
                "update:tests.second",
                "late:tests.first",
                "late:tests.second",
                "before-render:tests.first",
                "before-render:tests.second",
                "render:tests.first",
                "render:tests.second",
                "after-render:tests.first",
                "after-render:tests.second",
                "end:tests.first",
                "end:tests.second",
                "detach:tests.second",
                "dispose:tests.second",
                "detach:tests.first",
                "dispose:tests.first"
            ],
            events
        );
    }

    [Fact]
    public void SessionPublishesOwnerProvidedReferenceResolversAndPreservesValidatedBudgets()
    {
        using EngineHost host = CreateHost("References");
        RuntimeSessionOptions baseline = CreateOptions("references", RuntimeSessionKind.Play);
        var kind = new ReferenceKindID("tests.runtime.reference");
        var resolver = new MissingResolver(kind);
        var options = new RuntimeSessionOptions
        {
            kind = baseline.kind,
            applicationID = baseline.applicationID,
            createLogSink = baseline.createLogSink,
            assetResidencyBudgetBytes = 4096,
            fixedDeltaTime = baseline.fixedDeltaTime,
            jobExecutionMode = baseline.jobExecutionMode,
            referenceResolvers = [resolver]
        };

        using RuntimeSession session = host.CreateSession(options);
        var descriptor = new ReferenceDescriptor(kind, Guid.NewGuid(), lastKnownName: "Unavailable");

        Assert.Equal(4096, session.options.assetResidencyBudgetBytes);
        Assert.Equal(1, session.references.generation);
        ReferenceResolution resolution = session.references.Resolve(descriptor);
        Assert.Equal(ReferenceResolutionState.Missing, resolution.state);
        Assert.Same(descriptor, resolution.descriptor);
    }

    [Fact]
    public void DisposedHostRejectsNewSessions()
    {
        EngineHost host = CreateHost("Disposed");
        host.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => host.CreateSession(CreateOptions("disposed", RuntimeSessionKind.Edit))
        );
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private EngineHost CreateHost(string name)
        => new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeSessionTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();

    private RuntimeSessionOptions CreateOptions(
        string applicationID,
        RuntimeSessionKind kind
    ) => new()
    {
        kind = kind,
        applicationID = applicationID,
        createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(m_root, "Persistent", applicationID), "Logs")),
        fixedDeltaTime = 0.02f,
        jobExecutionMode = RuntimeJobExecutionMode.SingleThread
    };

    private sealed class ProjectSink : ILogSink, IDisposable
    {
        public List<string> messages { get; } = [];

        public bool disposed { get; private set; }

        public void Receive(LogEntry entry) => messages.Add(entry.message);

        public void Dispose() => disposed = true;
    }

    [RuntimeModule("tests.first")]
    private sealed class FirstProbe() : ProbeFeature("tests.first");

    [RuntimeModule("tests.second", order = -1, dependencies = ["tests.first"])]
    private sealed class SecondProbe() : ProbeFeature("tests.second");

    private abstract class ProbeFeature(string id) : RuntimeModule
    {
        private List<string> m_events = null!;

        protected override void OnStart(RuntimeContext context)
        {
            m_events = context.services.Get<List<string>>();
            m_events.Add($"attach:{id}");
        }

        protected override void OnBeginFrame(RuntimeContext context) => m_events.Add($"begin:{id}");

        protected override void OnUpdate(RuntimeContext context) => m_events.Add($"update:{id}");

        protected override void OnLateUpdate(RuntimeContext context) => m_events.Add($"late:{id}");

        protected override void OnPrepareOutput(RuntimeContext context) => m_events.Add($"before-render:{id}");

        protected override void OnProduceOutput(RuntimeContext context) => m_events.Add($"render:{id}");

        protected override void OnCompleteOutput(RuntimeContext context) => m_events.Add($"after-render:{id}");

        protected override void OnEndFrame(RuntimeContext context) => m_events.Add($"end:{id}");

        protected override void OnStop(RuntimeContext context)
        {
            m_events.Add($"detach:{id}");
            m_events.Add($"dispose:{id}");
        }
    }

    private sealed class MissingResolver(ReferenceKindID kind) : IReferenceResolver
    {
        public ReferenceKindID kindID { get; } = kind;

        public ReferenceResolution Resolve(ReferenceDescriptor descriptor)
            => new(descriptor, ReferenceResolutionState.Missing);
    }
}
