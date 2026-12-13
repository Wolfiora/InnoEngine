using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Mathematics;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;

namespace Inno.Editor.PlayMode.Tests;

public sealed class EditorPlayModeTests : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly ProjectName m_projectNames = new();
    private readonly RotationFactory m_rotations = new();
    private readonly string m_projectRoot = Path.Combine(Path.GetTempPath(), "InnoEditorPlayModeTests", Guid.NewGuid().ToString("N"));
    private readonly EngineHost m_engineHost;
    private readonly RuntimeSession m_editSession;
    private readonly AssetPipeline m_authoringAssets;
    private readonly ProjectSettingsStore m_projectSettings;
    private readonly IDisposable m_editScope;

    public EditorPlayModeTests()
    {
        Directory.CreateDirectory(Path.Combine(m_projectRoot, "Assets"));
        m_engineHost = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(EditorPlayModeTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        m_editSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Edit));
        m_editScope = m_editSession.EnterExecutionScope();
        m_authoringAssets = new AssetPipeline(
            m_engineHost.modules,
            m_engineHost.types,
            m_engineHost.serialization,
            new IdentityAllocator(),
            m_engineHost.diagnostics,
            m_engineHost.logs,
            new AssetPipelineOptions(
                Path.Combine(m_projectRoot, "Assets"),
                Path.Combine(m_projectRoot, "Library")
            )with { enableFileSystemWatcher = false }
        );
        m_projectSettings = new ProjectSettingsStore(
            new FileByteDocumentStore(Path.Combine(m_projectRoot, SettingsFileNames.PROJECT)),
            m_engineHost.types,
            m_engineHost.serialization,
            m_projectNames.Project(Path.GetFileName(m_projectRoot)),
            m_assetSerializationContext.Create(m_authoringAssets)
        );
    }

    public void Dispose()
    {
        m_projectSettings.Dispose();
        m_authoringAssets.Dispose();
        m_editScope.Dispose();
        m_editSession.Dispose();
        m_engineHost.Dispose();
        if (Directory.Exists(m_projectRoot))
        {
            Directory.Delete(m_projectRoot, recursive: true);
        }
    }

    [Fact]
    public void StateSubscriptionsNotifyAllObserversAndReleaseIndependently()
    {
        using var harness = new PlayModeHarness(
            m_projectRoot,
            m_engineHost,
            new FakeScriptCompilation(EditorScriptCompilationState.Ready),
            new FakeScenePlayMode()
        );
        int observed = 0;
        using IDisposable failing = harness.playMode.ListenStateChanges(_ => throw new InvalidOperationException("Rejected observer."));
        using IDisposable healthy = harness.playMode.ListenStateChanges(_ => observed++);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        AggregateException error = Assert.Throws<AggregateException>(() => harness.playMode.EnterPlayMode());
        Assert.Single(error.InnerExceptions);
        Assert.Equal(1, observed);
        Assert.Equal(EditorPlayModeState.Compiling, harness.playMode.state);
        failing.Dispose();
        healthy.Dispose();
        Assert.True(harness.playMode.ExitPlayMode());
        Assert.Equal(1, observed);
    }

    [Fact]
    public void PlayShortcutStopsTheSessionFromAFocusedGameView()
    {
        using var harness = new PlayModeHarness(
            m_projectRoot,
            m_engineHost,
            new FakeScriptCompilation(EditorScriptCompilationState.Ready),
            new FakeScenePlayMode()
        );
        using var modules = new ModuleHost(
            new ModuleHostOptions
            {
                catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorPlayModeController).Assembly)
            }
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var interactions = new EditorInteractionRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            types,
            m_engineHost.logs,
            [harness.playMode]
        );
        interactions.Start();
        Assert.True(harness.playMode.EnterPlayMode());
        harness.Update();
        harness.Update();
        Assert.Equal(EditorPlayModeState.Playing, harness.playMode.state);
        interactions.interactions.For("editor/game-view").Focus();
        interactions.HandleKeyPressed(new KeyPressedEvent(0, KeyCode.P, KeyModifier.Control));
        Assert.Equal(EditorPlayModeState.Stopping, harness.playMode.state);
        harness.Update();
        Assert.Equal(EditorPlayModeState.Editing, harness.playMode.state);
    }

    [Fact]
    public void ReloadGuardPreservesStartupCompilationAndPinsThePlayingGeneration()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Ready);
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, new FakeScenePlayMode());
        var reloads = new EditorReloadCoordinator();
        using IDisposable registration = reloads.RegisterGuard((IEditorReloadGuard)harness.playMode);
        Assert.True(reloads.CanRequestReload(out _));
        Assert.True(harness.playMode.EnterPlayMode());
        Assert.False(reloads.CanRequestReload(out string? reason));
        Assert.Contains("Stop Play Mode", reason);
        Assert.True(reloads.CanActivateReload(out _));
        harness.Update();
        Assert.Equal(EditorPlayModeState.Preparing, harness.playMode.state);
        Assert.False(reloads.CanActivateReload(out _));
        harness.Update();
        Assert.Equal(EditorPlayModeState.Playing, harness.playMode.state);
        Assert.False(m_engineHost.generations.TryAcquireChange("automatic reload", out _));
        Assert.False(reloads.CanActivateReload(out _));
        Assert.True(harness.playMode.ExitPlayMode());
        Assert.False(reloads.CanActivateReload(out _));
        harness.Update();
        Assert.Equal(EditorPlayModeState.Editing, harness.playMode.state);
        Assert.True(reloads.CanActivateReload(out _));
        m_engineHost.generations.EnsureReady("reload after stop");
    }

    [Fact]
    public void ReleasingGuardRegistrationDoesNotRetainItsBlockingState()
    {
        using var harness = new PlayModeHarness(
            m_projectRoot,
            m_engineHost,
            new FakeScriptCompilation(EditorScriptCompilationState.Compiling),
            new FakeScenePlayMode()
        );
        var reloads = new EditorReloadCoordinator();
        IDisposable registration = reloads.RegisterGuard((IEditorReloadGuard)harness.playMode);
        Assert.True(harness.playMode.EnterPlayMode());
        Assert.False(reloads.CanRequestReload(out _));
        registration.Dispose();
        registration.Dispose();
        Assert.True(reloads.CanRequestReload(out _));
    }

    [Fact]
    public void EntryWaitsForCompilationAndExitRestoresEditingHistory()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Compiling);
        var scenes = new FakeScenePlayMode();
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, scenes);
        Assert.True(harness.playMode.EnterPlayMode());
        harness.Update();
        Assert.Equal(EditorPlayModeState.Compiling, harness.playMode.state);
        Assert.Equal(0, scenes.beginCount);
        scripting.state = EditorScriptCompilationState.Ready;
        harness.Update();
        Assert.Equal(EditorPlayModeState.Preparing, harness.playMode.state);
        harness.Update();
        Assert.True(harness.playMode.state == EditorPlayModeState.Playing, harness.playMode.lastFailure);
        Assert.Equal(1, scenes.beginCount);
        Assert.Equal(1, harness.history.beginCount);
        Assert.Equal(0, harness.history.disposeCount);
        Assert.True(harness.playMode.ExitPlayMode());
        harness.Update();
        Assert.Equal(EditorPlayModeState.Editing, harness.playMode.state);
        Assert.Equal(1, scenes.restoreCount);
        Assert.Equal(1, harness.history.disposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingStopRetainsHistoryAndBlocksNewGenerationUntilWorkDrains(bool failSceneEntry)
    {
        var subsystem = new PendingPlaySubsystem();
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Ready);
        var scenes = new FakeScenePlayMode(_ =>
        {
            if (failSceneEntry)
            {
                throw new InvalidOperationException("Scene materialization failed");
            }
        });
        using var harness = new PlayModeHarness(
            m_projectRoot,
            m_engineHost,
            scripting,
            scenes,
            new RuntimeSubsystemBinding(new RuntimeSubsystemAttribute("test.pending-play"), _ => subsystem)
        );
        try
        {
            Assert.True(harness.playMode.EnterPlayMode());
            harness.Update();
            harness.Update();
            if (!failSceneEntry)
            {
                Assert.True(harness.playMode.ExitPlayMode());
                harness.Update();
            }

            Assert.Equal(EditorPlayModeState.Stopping, harness.playMode.state);
            Assert.Equal(0, harness.history.disposeCount);
            Assert.Throws<InvalidOperationException>(() => m_engineHost.generations.EnsureReady("reload while stopping"));
            Assert.False(harness.playMode.EnterPlayMode());
            Assert.Throws<RetirementPendingException>(harness.Dispose);
            Assert.Equal(0, harness.history.disposeCount);
            subsystem.work.SetResult();
            harness.Update();
            Assert.Equal(failSceneEntry ? EditorPlayModeState.Failed : EditorPlayModeState.Editing, harness.playMode.state);
            Assert.Equal(1, harness.history.disposeCount);
            Assert.True(subsystem.stopped);
            m_engineHost.generations.EnsureReady("reload after retirement");
        }
        finally
        {
            subsystem.work.TrySetResult();
            harness.Dispose();
        }
    }

    [Fact]
    public void CompilationFailureReturnsToEditWithoutReplacingScenes()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Failed);
        var scenes = new FakeScenePlayMode();
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, scenes);
        Assert.True(harness.playMode.EnterPlayMode());
        harness.Update();
        Assert.Equal(EditorPlayModeState.Failed, harness.playMode.state);
        Assert.Contains("valid script generation", harness.playMode.lastFailure, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, scenes.beginCount);
    }

    [Fact]
    public void EnteringPlayCanBeCancelledBeforeScriptsBecomeReady()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Compiling);
        var scenes = new FakeScenePlayMode();
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, scenes);
        Assert.True(harness.playMode.EnterPlayMode());
        Assert.True(harness.playMode.ExitPlayMode());
        harness.Update();
        Assert.Equal(EditorPlayModeState.Editing, harness.playMode.state);
        Assert.Equal(0, scenes.beginCount);
    }

    [Fact]
    public void HostLoopDispatchesGameLifecycleOnlyWhilePlaying()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Ready);
        CountingSystem? system = null;
        var scenes = new FakeScenePlayMode(world =>
        {
            var scene = new GameScene("Runtime");
            system = scene.AddSystem<CountingSystem>();
            world.LoadScene(scene);
        });
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, scenes);
        harness.Simulate(0.016f);
        Assert.Null(system);
        Assert.True(harness.playMode.EnterPlayMode());
        harness.Update();
        harness.Update();
        harness.Simulate(0.02f);
        Assert.NotNull(system);
        Assert.Equal(1, system.fixedCount);
        Assert.Equal(1, system.updateCount);
        Assert.Equal(1, system.lateCount);
    }

    [Fact]
    public void SimulationFailureRequestsAndCompletesSafeEditRestoration()
    {
        var scripting = new FakeScriptCompilation(EditorScriptCompilationState.Ready);
        var scenes = new FakeScenePlayMode(world =>
        {
            var scene = new GameScene("Runtime Failure");
            _ = scene.AddSystem<ThrowingSystem>();
            world.LoadScene(scene);
        });
        using var harness = new PlayModeHarness(m_projectRoot, m_engineHost, scripting, scenes);
        Assert.True(harness.playMode.EnterPlayMode());
        harness.Update();
        harness.Update();
        harness.Simulate(0.016f);
        Assert.Equal(EditorPlayModeState.Stopping, harness.playMode.state);
        harness.Update();
        Assert.Equal(EditorPlayModeState.Editing, harness.playMode.state);
        Assert.Equal(1, scenes.restoreCount);
        Assert.Contains("update failed", harness.playMode.lastFailure, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlayStartCaptureIsBoundedAndDetachedFromEditableScenes()
    {
        using var host = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        var first = new GameScene("First");
        var second = new GameScene("Second");
        GameObject source = second.CreateObject("Before capture");
        m_editSession.scenes.LoadSceneAdditive(first);
        m_editSession.scenes.LoadSceneAdditive(second, makeActive: true);
        Assert.Throws<InvalidDataException>(() => host.playMode.CaptureStartSceneSet(1, int.MaxValue));
        Assert.Throws<InvalidDataException>(() => host.playMode.CaptureStartSceneSet(2, 1));
        Assert.True(host.workspace.canPersist);
        Assert.Same(second, host.workspace.activeScene);

        (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) = host.playMode.CaptureStartSceneSet(2, int.MaxValue);
        source.name = "After capture";
        using RuntimeSession destination = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        destination.RestoreSceneSet(payloads, activeSceneID);

        Assert.Equal(first.identity.persistentID, destination.scenes.loadedScenes[0].identity.persistentID);
        GameScene active = Assert.IsType<GameScene>(destination.scenes.activeScene);
        Assert.Same(destination.scenes.loadedScenes[1], active);
        Assert.Equal(second.identity.persistentID, active.identity.persistentID);
        GameObject captured = Assert.Single(active.GetObjects());
        Assert.Equal(source.identity.persistentID, captured.identity.persistentID);
        Assert.Equal("Before capture", captured.name);
        Assert.Same(second, host.workspace.activeScene);
        IEditorSceneWorkspace workspace = host.workspace;
        IEditorScenePlayMode playMode = host.playMode;
        host.Dispose();
        Assert.Throws<ObjectDisposedException>(() => host.workspace);
        Assert.Throws<ObjectDisposedException>(() => workspace.activeScene);
        Assert.Throws<ObjectDisposedException>(() => playMode.CaptureStartSceneSet(2, int.MaxValue));
    }

    [Fact]
    public void SceneSessionRestoresGraphIdentitySelectionAndEditValues()
    {
        var selection = new FakeSelectionCoordinator();
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs,
            selection
        );
        IEditorSceneWorkspace workspace = workspaceHost.workspace;
        var editScene = new GameScene("Edit Scene");
        GameObject editObject = editScene.CreateObject("Edit Object");
        Guid sceneID = editScene.identity.persistentID;
        Guid objectID = editObject.identity.persistentID;
        SceneManager.LoadScene(editScene);
        selection.SetSelection(editObject);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        using IDisposable session = workspaceHost.playMode.BeginPlayMode(runtimeSession);
        GameScene runtimeScene;
        GameObject runtimeObject;
        using (runtimeSession.EnterExecutionScope())
        {
            runtimeScene = Assert.Single(SceneManager.loadedScenes);
            runtimeObject = Assert.Single(runtimeScene.GetObjects());
        }

        Assert.NotSame(editScene, runtimeScene);
        Assert.NotSame(editObject, runtimeObject);
        Assert.Equal(sceneID, runtimeScene.identity.persistentID);
        Assert.Equal(objectID, runtimeObject.identity.persistentID);
        Assert.Same(runtimeScene, Assert.Single(workspace.scenes));
        Assert.Same(runtimeScene, workspace.activeScene);
        Assert.Same(runtimeObject, selection.selectedTarget);
        Assert.False(workspace.canPersist);
        using (runtimeSession.EnterExecutionScope())
        {
            runtimeScene.name = "Runtime Scene";
            runtimeObject.name = "Runtime Object";
            _ = runtimeScene.CreateObject("Runtime Only");
        }

        Assert.False(workspace.IsDirty(runtimeScene));
        Assert.Throws<InvalidOperationException>(() => workspace.Save(runtimeScene, string.Empty));
        session.Dispose();
        GameScene restoredScene = Assert.Single(SceneManager.loadedScenes);
        GameObject restoredObject = Assert.Single(restoredScene.GetObjects());
        Assert.Same(editScene, restoredScene);
        Assert.Same(editObject, restoredObject);
        Assert.Equal("Edit Scene", restoredScene.name);
        Assert.Equal("Edit Object", restoredObject.name);
        Assert.Same(editObject, selection.selectedTarget);
        Assert.Same(editScene, Assert.Single(workspace.scenes));
        Assert.Same(editScene, workspace.activeScene);
        Assert.True(workspace.canPersist);
    }

    [Fact]
    public void DeletingTheLastRuntimeSceneRestoresTheEditSceneOnExit()
    {
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        var editScene = new GameScene("Edit Scene");
        SceneManager.LoadScene(editScene);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        IDisposable playLease = workspaceHost.playMode.BeginPlayMode(runtimeSession);
        using (runtimeSession.EnterExecutionScope())
        {
            GameScene runtimeScene = Assert.Single(SceneManager.loadedScenes);
            Assert.NotSame(editScene, runtimeScene);
            Assert.True(SceneManager.UnloadScene(runtimeScene));
            Assert.Empty(SceneManager.loadedScenes);
        }

        playLease.Dispose();
        Assert.Same(editScene, Assert.Single(SceneManager.loadedScenes));
        Assert.Same(editScene, Assert.Single(workspaceHost.workspace.scenes));
        Assert.True(workspaceHost.workspace.canPersist);
    }

    [Fact]
    public void SceneSessionMaterializesSerializedAssetReferences()
    {
        string sourcePath = Path.Combine(m_projectRoot, "Assets", "Text", "shared.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        File.WriteAllText(sourcePath, "shared");
        var assetPath = new AssetPath(new AssetSourceID(), "Text/shared.txt");
        Assert.True(m_authoringAssets.Import(assetPath));
        TextAsset asset = m_authoringAssets.Load<TextAsset>(assetPath);
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        var editScene = new GameScene("Asset Reference Scene");
        editScene.CreateObject("Asset Reference").AddComponent<PlayModeAssetReferenceBehavior>().asset = asset;
        SceneManager.LoadScene(editScene);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        using IDisposable playLease = workspaceHost.playMode.BeginPlayMode(runtimeSession);
        using IDisposable runtimeScope = runtimeSession.EnterExecutionScope();
        GameObject runtimeObject = Assert.Single(Assert.Single(SceneManager.loadedScenes).GetObjects());
        TextAsset? runtimeAsset = runtimeObject.GetComponent<PlayModeAssetReferenceBehavior>().asset;
        Assert.Same(asset, runtimeAsset);
    }

    [Fact]
    public void GamePresentationSwitchesFromEditToPlayAndBackWithoutSharingObjects()
    {
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        IEditorGameScenePresentation presentation = workspaceHost.gamePresentation;
        var editScene = new GameScene("Edit Presentation");
        GameObject editObject = editScene.CreateObject("Edit Object");
        SceneManager.LoadScene(editScene);
        using ContentReadScope editing = presentation.Capture();
        Assert.Same(editScene, Assert.Single(editing.GetValues<GameScene>()));
        Assert.Equal(editScene.identity.persistentID, editing.activeContent);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        IDisposable playLease = workspaceHost.playMode.BeginPlayMode(runtimeSession);
        using ContentReadScope playing = presentation.Capture();
        GameScene runtimeScene = Assert.Single(playing.GetValues<GameScene>());
        GameObject runtimeObject = Assert.Single(runtimeScene.GetObjects());
        Assert.NotSame(editScene, runtimeScene);
        Assert.NotSame(editObject, runtimeObject);
        Assert.Equal(runtimeScene.identity.persistentID, playing.activeContent);
        runtimeObject.name = "Runtime Object";
        runtimeObject.transform.localRotation = m_rotations.FromEulerAnglesXYZDegrees(new Vector3(0f, 0f, 90f));
        Assert.Equal("Runtime Object", Assert.Single(Assert.Single(playing.GetValues<GameScene>()).GetObjects()).name);
        Assert.Equal(
            90f,
            Assert.Single(Assert.Single(playing.GetValues<GameScene>()).GetObjects()).transform.localRotation.ToEulerAnglesXYZDegrees().z,
            precision: 3
        );
        Assert.Equal("Edit Object", editObject.name);
        Assert.Equal(new Quaternion(0, 0, 0, 1), editObject.transform.localRotation);
        playLease.Dispose();
        using ContentReadScope restored = presentation.Capture();
        Assert.Same(editScene, Assert.Single(restored.GetValues<GameScene>()));
        Assert.Equal(editScene.identity.persistentID, restored.activeContent);
        Assert.Equal("Edit Object", Assert.Single(editScene.GetObjects()).name);
    }

    [Fact]
    public void RejectedPlayWorldDoesNotReplaceTheEditPresentation()
    {
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        IEditorGameScenePresentation presentation = workspaceHost.gamePresentation;
        var editScene = new GameScene("Edit Presentation");
        SceneManager.LoadScene(editScene);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        using (runtimeSession.EnterExecutionScope())
        {
            runtimeSession.scenes.LoadScene(new GameScene("Unexpected Existing Runtime Scene"));
        }
        Assert.Throws<InvalidOperationException>(() => workspaceHost.playMode.BeginPlayMode(runtimeSession));
        using ContentReadScope snapshot = presentation.Capture();
        Assert.Same(editScene, Assert.Single(snapshot.GetValues<GameScene>()));
        Assert.Equal(editScene.identity.persistentID, snapshot.activeContent);
        Assert.True(workspaceHost.workspace.canPersist);
    }

    [Fact]
    public void ScenePresentationScopeRejectsStalePlayRootsAfterStop()
    {
        using var workspaceHost = new EditorSceneWorkspaceHost(
            m_editSession,
            m_authoringAssets,
            m_projectSettings,
            m_engineHost.types,
            m_engineHost.serialization,
            m_engineHost.logs
        );
        var editScene = new GameScene("Identity Presentation");
        SceneManager.LoadScene(editScene);
        using RuntimeSession runtimeSession = m_engineHost.CreateSession(CreateSessionOptions(RuntimeSessionKind.Play));
        IDisposable playLease = workspaceHost.playMode.BeginPlayMode(runtimeSession);
        using ContentReadScope playing = workspaceHost.gamePresentation.Capture();
        Identity captured = Assert.Single(playing.contents);
        Assert.Equal(editScene.identity.persistentID, captured.persistentID);
        Assert.NotEqual(editScene.identity.runtimeIdentity, captured.runtimeIdentity);
        playLease.Dispose();
        runtimeSession.Dispose();
        Assert.Empty(playing.GetValues<GameScene>());
        Assert.False(playing.TryGetValue<GameScene>(captured.persistentID, out _));
        using ContentReadScope editing = workspaceHost.gamePresentation.Capture();
        Assert.Same(editScene, Assert.Single(editing.GetValues<GameScene>()));
        playing.Dispose();
        Assert.Throws<ObjectDisposedException>(() => playing.GetValues<GameScene>());
    }

    private RuntimeSessionOptions CreateSessionOptions(RuntimeSessionKind kind)
    {
        string applicationID = kind == RuntimeSessionKind.Edit ? "inno.tests.edit" : "inno.tests.play";
        return new RuntimeSessionOptions
        {
            kind = kind,
            applicationID = applicationID,
            createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(m_projectRoot, "PersistentData", applicationID), "Logs")),
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread
        };
    }

    public sealed class CountingSystem : GameSystem
    {
        public int fixedCount { get; private set; }
        public int updateCount { get; private set; }
        public int lateCount { get; private set; }

        protected override void OnFixedUpdate() => fixedCount++;

        protected override void OnUpdate() => updateCount++;

        protected override void OnLateUpdate() => lateCount++;
    }

    public sealed class ThrowingSystem : GameSystem
    {
        protected override void OnUpdate() => throw new InvalidOperationException("Injected simulation failure.");
    }

    private sealed class PlayModeHarness : IDisposable
    {
        private readonly EditorPlayModeController m_controller;
        private readonly FakeHistoryIsolation m_history = new();

        internal PlayModeHarness(
            string projectRoot,
            EngineHost engineHost,
            IEditorScriptCompilation scripting,
            IEditorScenePlayMode scenes,
            RuntimeSubsystemBinding? factory = null
        ) {
            m_controller = new EditorPlayModeController(
                engineHost,
                new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Play,
                    applicationID = "inno.tests.play",
                    createLogSink = _ => new FileLogSink(
                        Path.Combine(Path.Combine(projectRoot, "PersistentData", "inno.tests.play"), "Logs")
                    ),
                    jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                    createSubsystems = _ => factory is null ? [] : [factory]
                },
                scenes,
                scripting,
                m_history,
                engineHost.logs
            );
        }

        public void Dispose() => m_controller.Dispose();

        internal IEditorPlayMode playMode => m_controller;
        internal FakeHistoryIsolation history => m_history;

        internal void Update() => m_controller.AdvanceTransition();

        internal void Simulate(float deltaTime) => m_controller.Tick(deltaTime);
    }

    private sealed class FakeScriptCompilation(EditorScriptCompilationState initialState) : IEditorScriptCompilation
    {
        private EditorScriptCompilationState m_state = initialState;
        private FakeCompilationTicket? m_ticket;

        public bool requiresExclusiveProgress => false;
        public EditorScriptCompilationProgress progress => new(0, 0f, "Test script status.", false);

        public IScriptCompilationTicket? currentTicket => m_ticket;

        public EditorScriptCompilationState state
        {
            get => m_state;
            set
            {
                m_state = value;
                m_ticket?.SetState(value);
            }
        }

        public ScriptCompilationResult? lastCompilation => null;

        public void CancelCompilation(long operationID) {}

        public IScriptCompilationTicket RequestCompilation()
        {
            m_ticket = new FakeCompilationTicket();
            m_ticket.SetState(m_state);
            return m_ticket;
        }
    }

    private sealed class PendingPlaySubsystem : RuntimeSubsystem
    {
        internal bool stopped;

        internal TaskCompletionSource work { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void OnActivate() => lifetime.Track(work.Task);

        protected override void OnStop() => stopped = true;
    }

    private sealed class FakeCompilationTicket : IScriptCompilationTicket
    {
        public long requestID => 1;
        public ScriptCompilationTicketState state { get; private set; }
        public string status => "Test compilation ticket.";
        public ScriptCompilationResult? result => null;

        public bool isCompleted
            => state is ScriptCompilationTicketState.Succeeded
               or ScriptCompilationTicketState.Failed
               or ScriptCompilationTicketState.Canceled
               or ScriptCompilationTicketState.Superseded;

        internal void SetState(EditorScriptCompilationState value)
            => state = value switch
            {
                EditorScriptCompilationState.Ready => ScriptCompilationTicketState.Succeeded,
                EditorScriptCompilationState.Failed => ScriptCompilationTicketState.Failed,
                _ => ScriptCompilationTicketState.Compiling
            };
    }

    private sealed class FakeScenePlayMode(Action<SceneWorld>? populate = null) : IEditorScenePlayMode
    {
        public (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) CaptureStartSceneSet(
            int maximumScenes,
            int maximumBytes,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public void RefreshPlayMode(
            IReadOnlyList<Guid> sceneIDs,
            Guid? activeSceneID,
            IReadOnlyList<ReadOnlyMemory<byte>> payloads
        ) => throw new NotSupportedException();

        public IDisposable BeginPlayMode(
            RuntimeSession runtimeSession,
            Func<Guid, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? inspectObject = null
        ) {
            beginCount++;
            populate?.Invoke(runtimeSession.scenes);
            return new Session(this);
        }

        internal int beginCount { get; private set; }
        internal int restoreCount { get; private set; }

        private sealed class Session(FakeScenePlayMode owner) : IDisposable
        {
            private bool m_restored;

            public void Dispose()
            {
                if (m_restored)
                {
                    return;
                }
                m_restored = true;
                owner.restoreCount++;
            }
        }
    }

    private sealed class FakeSelectionCoordinator : IEditorSelectionCoordinator
    {
        public object? selectedTarget { get; private set; }

        public IDisposable RegisterIdentityDomain(IdentityAllocator allocator) => new LifetimeScope();

        public void SetSelection(object? target) => selectedTarget = target;
    }

    private sealed class FakeHistoryIsolation : IEditorHistoryIsolation
    {
        public IDisposable BeginHistoryIsolation()
        {
            beginCount++;
            return new Lease(this);
        }

        internal int beginCount { get; private set; }
        internal int disposeCount { get; private set; }

        private sealed class Lease(FakeHistoryIsolation owner) : IDisposable
        {
            private bool m_disposed;

            public void Dispose()
            {
                if (m_disposed)
                {
                    return;
                }
                m_disposed = true;
                owner.disposeCount++;
            }
        }
    }
}
