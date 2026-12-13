using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Input.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Storage.Runtime;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ReopeningTheProjectRevokesPreviousPreviewQueriesAndRoutes()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        EditorPreviewOptions options = PreviewComposition(routing: inputs);
        using InteractionFixture first = OpenPreviews(options);
        GameScene original = first.scenes.LoadNewSceneAdditive();
        _ = original.AddSystem<PreviewCounterSystem>();
        using EditorActionClient retired = first.interactions.CreateClient();
        Assert.True(StartPreview(first, retired, original, 2).succeeded);
        Assert.True(first.interactions.TryGetModule(out IEditorPreviewSessions? previous));
        string oldViewport = "inno.editor.preview." + Assert.Single(previous!.Capture()).id.ToString("N");
        Assert.True(inputs.Contains(oldViewport));

        first.Dispose();
        Assert.False(inputs.Contains(oldViewport));
        using InteractionFixture reopened = OpenPreviews(options);
        Assert.True(reopened.interactions.TryGetModule(out IEditorPreviewSessions? active));
        Assert.Empty(active!.Capture());
        GameScene source = reopened.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient current = reopened.interactions.CreateClient();
        Assert.True(StartPreview(reopened, current, source, 3).succeeded);
        string viewport = "inno.editor.preview." + Assert.Single(active.Capture()).id.ToString("N");

        retired.Dispose();
        Assert.Throws<InvalidOperationException>(() => previous.Capture());
        Assert.True(inputs.Contains(viewport));
        current.Dispose();
        Assert.False(inputs.Contains(viewport));
        Assert.Empty(active.Capture());
    }

    [Fact]
    public void PreviewActionsOwnIndependentRoutedInputAndRetireTheirEndpoints()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using InteractionFixture host = OpenPreviews(PreviewComposition(routing: inputs));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient first = host.interactions.CreateClient();
        using EditorActionClient second = host.interactions.CreateClient();
        EditorActionResult one = StartPreview(host, first, source, 2);
        EditorActionResult two = StartPreview(host, second, source, 8);
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        EditorPreviewSnapshot firstState = previews!.Capture().Single(value => value.clientID == first.id);
        EditorPreviewSnapshot secondState = previews.Capture().Single(value => value.clientID == second.id);
        string firstViewport = "inno.editor.preview." + firstState.id.ToString("N");
        string secondViewport = "inno.editor.preview." + secondState.id.ToString("N");
        PreviewCounterSystem firstSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, one).GetSystems()));
        PreviewCounterSystem secondSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, two).GetSystems()));
        inputs.BeginFrame();
        inputs.Report(firstViewport, 1, Vector2.Zero, new Vector2(100), true, true);
        inputs.CompleteFrame();
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, one.objects)).succeeded);
        Assert.True(second.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, two.objects)).succeeded);
        Assert.True(firstSystem.keyDown);
        Assert.False(secondSystem.keyDown);
        inputs.BeginFrame();
        inputs.Report(secondViewport, 1, Vector2.Zero, new Vector2(100), true, true);
        inputs.CompleteFrame();
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, one.objects)).succeeded);
        Assert.True(second.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, two.objects)).succeeded);
        Assert.False(firstSystem.keyDown);
        Assert.True(secondSystem.keyDown);
        first.Dispose();
        Assert.False(inputs.Contains(firstViewport));
        Assert.True(inputs.Contains(secondViewport));
        second.Dispose();
        Assert.False(inputs.Contains(secondViewport));
        Assert.Empty(previews.Capture());
    }

    [Fact]
    public void PreviewRetirementKeepsItsDependenciesUntilAdmittedWorkFinishes()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<EventInputSource> inputs = [];
        EditorPreviewOptions composition = PreviewComposition(inputs.Add);
        using InteractionFixture host = OpenPreviews(
            new EditorPreviewOptions
            {
                createSubsystems = (
                    session,
                    resources,
                    viewportID
                ) =>
                {
                    resources.Track(pending.Task);
                    return composition.createSubsystems(session, resources, viewportID);
                }
            }
        );
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient client = host.interactions.CreateClient();
        GameScene preview = ResolvePreview(host, StartPreview(host, client, source, 1));
        try
        {
            Assert.Throws<RetirementPendingException>(client.Dispose);
            Assert.False(preview.isDestroyed);
            inputs[0].ProcessEvent(new KeyPressedEvent(0, KeyCode.A));
            host.Update(0);
            Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
            Assert.True(Assert.Single(previews!.Capture()).retiring);
        }
        finally
        {
            pending.TrySetResult();
        }
        host.Update(0);
        client.Dispose();
        Assert.True(preview.isDestroyed);
        Assert.Throws<ObjectDisposedException>(() => inputs[0].ProcessEvent(new KeyPressedEvent(0, KeyCode.A)));
    }

    [Fact]
    public void ConcurrentPreviewsKeepSeparateCadencesAcrossPauseAndRetirement()
    {
        using InteractionFixture host = OpenPreviews(PreviewComposition());
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient slow = host.interactions.CreateClient();
        using EditorActionClient fast = host.interactions.CreateClient();
        Assert.Equal(EditorActionStatus.InvalidArguments, StartPreview(host, slow, source, 0, 241).status);
        EditorActionResult first = StartPreview(host, slow, source, 0, 30);
        EditorActionResult second = StartPreview(host, fast, source, 0, 60);
        GameScene firstScene = ResolvePreview(host, first);
        PreviewCounterSystem firstSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(firstScene.GetSystems()));
        PreviewCounterSystem secondSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, second).GetSystems()));
        Assert.True(slow.Execute(new EditorActionRequest(EditorPreviewActionIDs.RESUME, first.objects)).succeeded);
        Assert.True(fast.Execute(new EditorActionRequest(EditorPreviewActionIDs.RESUME, second.objects)).succeeded);
        for (int frame = 0; frame < 6; frame++)
        {
            host.Update(1f / 60);
        }
        Assert.Equal(3, firstSystem.count);
        Assert.Equal(6, secondSystem.count);
        Assert.True(slow.Execute(new EditorActionRequest(EditorPreviewActionIDs.PAUSE, first.objects)).succeeded);
        host.Update(1f / 60);
        Assert.Equal(3, firstSystem.count);
        Assert.True(slow.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, first.objects)).succeeded);
        Assert.Equal(4, firstSystem.count);
        Assert.True(slow.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, first.objects)).succeeded);
        host.Update(1f / 60);
        Assert.True(firstScene.isDestroyed);
        Assert.Equal(8, secondSystem.count);
    }

    [Fact]
    public void PreviewsUseIndependentScenesAndStorageThroughNormalGameSystems()
    {
        List<EventInputSource> inputs = [];
        using InteractionFixture host = OpenPreviews(PreviewComposition(inputs.Add));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        source.name = "Editing";
        PreviewCounterSystem original = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient first = host.interactions.CreateClient();
        using EditorActionClient second = host.interactions.CreateClient();
        EditorActionResult one = StartPreview(host, first, source, 2);
        EditorActionResult two = StartPreview(host, second, source, 8);
        GameScene firstScene = ResolvePreview(host, one);
        GameScene secondScene = ResolvePreview(host, two);
        PreviewCounterSystem firstSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(firstScene.GetSystems()));
        PreviewCounterSystem secondSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(secondScene.GetSystems()));
        Assert.Equal(source.identity.persistentID, firstScene.identity.persistentID);
        Assert.Equal(source.identity.persistentID, secondScene.identity.persistentID);
        Assert.NotEqual(firstScene.identity.runtimeIdentity, secondScene.identity.runtimeIdentity);
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        Assert.Equal(2, previews!.Capture().Count);
        Assert.Equal(
            EditorActionStatus.Unavailable,
            first.Execute(
                host.interactions.CreateRequest(EditorPreviewActionIDs.RENDER, new EditorPreviewRender(), one.objects)
            ).status
        );
        Assert.False(previews.TryGetOutput(previews.Capture()[0].id, out _));
        Assert.Equal(
            EditorActionStatus.Conflict,
            second.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, one.objects)).status
        );
        inputs[0].ProcessEvent(new KeyPressedEvent(0, KeyCode.A));
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, one.objects)).succeeded);
        Assert.Equal(3, firstSystem.count);
        Assert.Equal(-1, firstSystem.previousSave);
        Assert.Equal(8, secondSystem.count);
        Assert.True(second.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, two.objects)).succeeded);
        Assert.Equal(9, secondSystem.count);
        Assert.True(firstSystem.keyDown);
        Assert.False(secondSystem.keyDown);
        Assert.Equal(-1, secondSystem.previousSave);
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, one.objects)).succeeded);
        Assert.Equal(4, firstSystem.count);
        Assert.Equal(3, firstSystem.previousSave);
        Assert.Equal(0, original.count);
        Assert.Equal("Editing", source.name);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        first.Dispose();
        Assert.True(firstScene.isDestroyed);
        Assert.True(firstSystem.destroyed);
        Assert.Single(previews.Capture());
        Assert.False(secondScene.isDestroyed);
        Assert.Equal(
            EditorActionStatus.TargetUnavailable,
            second.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, one.objects)).status
        );
        second.Dispose();
        Assert.True(secondScene.isDestroyed);
        Assert.True(secondSystem.destroyed);
        Assert.Empty(previews.Capture());
    }

    [Fact]
    public void RejectedCandidatePreservesRunningPreviewAndSourceUnloadRetiresIt()
    {
        using InteractionFixture host = OpenPreviews(PreviewComposition());
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient client = host.interactions.CreateClient();
        EditorActionResult started = StartPreview(host, client, source, 10);
        GameScene preview = ResolvePreview(host, started);
        EditorActionResult rejected = StartPreview(host, client, source, 255);
        Assert.Equal(EditorActionStatus.Failed, rejected.status);
        Assert.Contains("Rejected initial state", rejected.message);
        Assert.Equal(
            EditorActionStatus.InvalidArguments,
            client.Execute(
                host.interactions.CreateRequest(
                    EditorPreviewActionIDs.START,
                    new EditorPreviewStart { initializer = Guid.NewGuid() },
                    [EditorObjectReference.Capture(source)]
                )
            ).status
        );
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        Assert.Single(previews!.Capture());
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.RESUME, started.objects)).succeeded);
        host.Update(0.02f);
        Assert.Equal(11, Assert.IsType<PreviewCounterSystem>(Assert.Single(preview.GetSystems())).count);
        host.scenes.UnloadScene(source);
        host.Update(0);
        Assert.True(preview.isDestroyed);
        Assert.Empty(previews.Capture());
    }

    [Fact]
    public void UnownedAndTransactionalStartsAreRejectedAndHostRetiresLivePreviews()
    {
        using InteractionFixture host = OpenPreviews(PreviewComposition());
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        EditorActionRequest request = host.interactions.CreateRequest(
            EditorPreviewActionIDs.START,
            new EditorPreviewStart(),
            [EditorObjectReference.Capture(source)]
        );
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(request).status);
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Cannot undo simulation").operationID;
        Assert.Equal(EditorActionStatus.Unavailable, client.Update(operation, request).status);
        GameScene preview = ResolvePreview(host, StartPreview(host, client, source, 4));
        host.Dispose();
        Assert.True(preview.isDestroyed);
        client.Dispose();
    }

    private InteractionFixture OpenPreviews(EditorPreviewOptions preview)
        => OpenInteractions(
            CreateOptions(),
            (
                _,
                _
            ) => preview.inputs is { } inputs ? [preview, inputs] : [preview]
        );

    private static EditorActionResult StartPreview(
        InteractionFixture host,
        EditorActionClient client,
        GameScene source,
        byte initial,
        int frameRate = 0
    ) => client.Execute(
        host.interactions.CreateRequest(EditorPreviewActionIDs.START, new EditorPreviewStart
        {
            initializer = Guid.Parse("f08f734d-3182-456e-bce0-e45f60211049"),
            initialState = [initial],
            frameRate = frameRate,
            paused = true
        }, [EditorObjectReference.Capture(source)])
    );

    private static GameScene ResolvePreview(
        InteractionFixture host,
        EditorActionResult result
    ) {
        Assert.True(result.succeeded, result.message);
        Assert.True(host.interactions.TryResolveIdentity(Assert.Single(result.objects).runtimeIdentity, out IdentityObject? target));
        return Assert.IsType<GameScene>(target);
    }

    private static EditorPreviewOptions PreviewComposition(
        Action<EventInputSource>? created = null,
        EditorViewportInputs? routing = null
    ) => new()
    {
        inputs = routing,
        createSubsystems = (
            session,
            resources,
            viewportID
        ) =>
        {
            EventInputSource input = resources.Own(new EventInputSource(0));
            if (routing is not null)
            {
                resources.Own(routing.Register(viewportID, input.ProcessEvent, () => input.textInputRequest));
            }
            created?.Invoke(input);
            return
            [
                RuntimeSubsystemBinding.For<InputRuntime>(_ => new InputRuntime(input.CreateBackend(), session.identities, session.events)),
                RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage()))
            ];
        }
    };
}
