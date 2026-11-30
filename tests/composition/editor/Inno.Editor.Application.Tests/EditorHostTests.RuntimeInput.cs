using System;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void RuntimeInputReachesOnlyTheTargetPreviewAndPlayWorlds()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        using var gameInput = new EventInputSource(0);
        using IDisposable gameView = routing.Register(
            EditorViewportInputs.C_GAME_VIEW,
            gameInput.ProcessEvent,
            () => gameInput.textInputRequest
        );
        using EditorHost host = EditorHost.Open(
            CreateOptions(previews: PreviewComposition(routing: routing), playMode: PlayModeComposition(gameInput))
        );
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient owner = host.interactions.CreateClient();
        using EditorActionClient other = host.interactions.CreateClient();
        EditorActionResult first = StartPreview(host, owner, source, 1);
        EditorActionResult second = StartPreview(host, other, source, 1);
        PreviewCounterSystem firstSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, first).GetSystems()));
        PreviewCounterSystem secondSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, second).GetSystems()));
        EditorActionResult foreign = other.Execute(InputRequest(host, EditorRuntimeInputKind.KeyDown, first));
        Assert.Equal(EditorActionStatus.Conflict, foreign.status);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.KeyDown, first)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, first.objects)).succeeded);
        Assert.True(other.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, second.objects)).succeeded);
        Assert.True(firstSystem.keyDown);
        Assert.False(secondSystem.keyDown);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.KeyUp, first)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.C_STEP, first.objects)).succeeded);
        Assert.False(firstSystem.keyDown);
        owner.Dispose();
        other.Dispose();
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot playing = PumpPlayMode(host, EditorPlayModeState.Playing);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        GameScene playScene = Assert.IsType<GameScene>(
            host.interactions.TryResolveIdentity(Assert.Single(playing.scenes).runtimeIdentity, out var resolved) ? resolved : null
        );
        PreviewCounterSystem playSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(playScene.GetSystems()));
        EditorActionResult injected = host.interactions.Execute(
            host.interactions.CreateRequest(
                "runtime/input",
                new EditorRuntimeInput { kind = EditorRuntimeInputKind.KeyDown, key = KeyCode.A },
                playing.scenes
            )
        );
        Assert.True(injected.succeeded, injected.message);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/step")).succeeded);
        Assert.True(playSystem.keyDown);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, EditorPlayModeState.Editing);
        _ = Assert.Throws<ArgumentException>(
            () => host.interactions.CreateRequest(
                "runtime/input",
                new EditorRuntimeInput { kind = EditorRuntimeInputKind.KeyUp, key = KeyCode.A },
                playing.scenes
            )
        );
    }

    private static EditorActionRequest InputRequest(
        EditorHost host,
        EditorRuntimeInputKind kind,
        EditorActionResult preview
    ) => host.interactions.CreateRequest(
        "runtime/input",
        new EditorRuntimeInput { kind = kind, key = KeyCode.A },
        preview.objects
    );
}
