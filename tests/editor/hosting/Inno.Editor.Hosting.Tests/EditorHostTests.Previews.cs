using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Input.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Storage.Runtime;

namespace Inno.Editor.Hosting.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void PreviewRetirementKeepsItsDependenciesUntilAdmittedWorkFinishes()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<EventInputSource> inputs = [];
        EditorPreviewOptions composition = PreviewComposition(inputs.Add);
        using EditorHost host = EditorHost.Open(
            CreateOptions(previews: new EditorPreviewOptions
            {
                createSubsystems = (
                    session,
                    resources
                ) =>
                {
                    resources.Track(pending.Task);
                    return composition.createSubsystems(session, resources);
                }
            })
        );
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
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
    public void PreviewsUseIndependentScenesAndStorageThroughNormalGameSystems()
    {
        List<EventInputSource> inputs = [];
        using EditorHost host = EditorHost.Open(CreateOptions(previews: PreviewComposition(inputs.Add)));
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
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
                host.interactions.CreateRequest(EditorPreviewActionIDs.C_RENDER, new EditorPreviewRender(), one.objects)
            ).status
        );
        Assert.False(previews.TryGetOutput(previews.Capture()[0].id, out _));
        Assert.Equal(
            EditorActionStatus.Conflict,
            second.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, one.objects)).status
        );
        inputs[0].ProcessEvent(new KeyPressedEvent(0, KeyCode.A));
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, one.objects)).succeeded);
        Assert.Equal(3, firstSystem.count);
        Assert.Equal(-1, firstSystem.previousSave);
        Assert.Equal(8, secondSystem.count);
        Assert.True(second.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, two.objects)).succeeded);
        Assert.Equal(9, secondSystem.count);
        Assert.True(firstSystem.keyDown);
        Assert.False(secondSystem.keyDown);
        Assert.Equal(-1, secondSystem.previousSave);
        Assert.True(first.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, one.objects)).succeeded);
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
            second.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STOP, one.objects)).status
        );
        second.Dispose();
        Assert.True(secondScene.isDestroyed);
        Assert.True(secondSystem.destroyed);
        Assert.Empty(previews.Capture());
    }

    [Fact]
    public void RejectedCandidatePreservesRunningPreviewAndSourceUnloadRetiresIt()
    {
        using EditorHost host = EditorHost.Open(CreateOptions(previews: PreviewComposition()));
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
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
                    EditorPreviewActionIDs.C_START,
                    new EditorPreviewStart { initializer = Guid.NewGuid() },
                    [EditorObjectReference.Capture(source)]
                )
            ).status
        );
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        Assert.Single(previews!.Capture());
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_RESUME, started.objects)).succeeded);
        host.Update(0.02f);
        Assert.Equal(11, Assert.IsType<PreviewCounterSystem>(Assert.Single(preview.GetSystems())).count);
        host.session.scenes.UnloadScene(source);
        host.Update(0);
        Assert.True(preview.isDestroyed);
        Assert.Empty(previews.Capture());
    }

    [Fact]
    public void UnownedAndTransactionalStartsAreRejectedAndHostRetiresLivePreviews()
    {
        using EditorHost host = EditorHost.Open(CreateOptions(previews: PreviewComposition()));
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        EditorActionRequest request = host.interactions.CreateRequest(
            EditorPreviewActionIDs.C_START,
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

    private static EditorActionResult StartPreview(
        EditorHost host,
        EditorActionClient client,
        GameScene source,
        byte initial
    ) => client.Execute(
        host.interactions.CreateRequest(EditorPreviewActionIDs.C_START, new EditorPreviewStart
        {
            initializer = Guid.Parse("f08f734d-3182-456e-bce0-e45f60211049"),
            initialState = [initial],
            paused = true
        }, [EditorObjectReference.Capture(source)])
    );

    private static GameScene ResolvePreview(
        EditorHost host,
        EditorActionResult result
    ) {
        Assert.True(result.succeeded, result.message);
        Assert.True(host.interactions.TryResolveIdentity(Assert.Single(result.objects).runtimeIdentity, out IdentityObject? target));
        return Assert.IsType<GameScene>(target);
    }

    private static EditorPreviewOptions PreviewComposition(Action<EventInputSource>? created = null)
        => new()
    {
        createSubsystems = (
            session,
            resources
        ) =>
        {
            EventInputSource input = resources.Own(new EventInputSource(0));
            created?.Invoke(input);
            return
            [
                RuntimeSubsystemBinding.For<InputRuntime>(_ => new InputRuntime(input.CreateBackend(), session.identities, session.events)),
                RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage()))
            ];
        }
    };
}
