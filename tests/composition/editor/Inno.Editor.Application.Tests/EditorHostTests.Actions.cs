using System;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ExplicitRequestsOwnTheirArgumentsAndIgnoreCurrentSelection()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        GameObject unrelated = edits.CreateGameObject(scene);
        string original = first.name;
        host.interactions.SetSelection(unrelated);
        IEditorActions actions = host.interactions;
        EditorObjectReference[] targets = [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)];
        EditorActionRequest request = actions.CreateRequest("tests/request", "Renamed", targets);
        targets[0] = EditorObjectReference.Capture(unrelated);
        byte[] bytes = request.ReadArguments();
        bytes[0] ^= 255;
        string? previousHistory = host.interactions.history.undoName;
        Assert.True(actions.Query(request).canExecute);
        Assert.Equal(previousHistory, host.interactions.history.undoName);
        Assert.Equal(original, first.name);
        EditorActionResult result = actions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal([first.identity.persistentID, second.identity.persistentID], result.objects.Select(value => value.persistentID));
        Assert.Equal("Renamed", first.name);
        Assert.Equal("Renamed", second.name);
        Assert.NotEqual("Renamed", unrelated.name);
        Assert.Equal("Rename explicit targets", host.interactions.history.undoName);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(original, first.name);
        Assert.Equal(original, second.name);
    }

    [Fact]
    public void CorruptArgumentsAndWrongContractsCannotReachTheDomain()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameObject target = edits!.CreateGameObject(host.scenes.LoadNewSceneAdditive());
        IEditorActions actions = host.interactions;
        EditorActionRequest valid = actions.CreateRequest("tests/request", "Changed", [EditorObjectReference.Capture(target)]);
        byte[] bytes = valid.ReadArguments();
        var corrupt = new EditorActionRequest(valid.action, valid.argumentContract, bytes.AsSpan(0, bytes.Length / 2), valid.targets);
        var wrongContract = new EditorActionRequest(valid.action, "unregistered/type", bytes, valid.targets);
        string original = target.name;
        string? history = host.interactions.history.undoName;
        foreach (EditorActionRequest request in new[] { corrupt, wrongContract })
        {
            Assert.Equal(EditorActionStatus.InvalidArguments, actions.Query(request).status);
            Assert.Equal(EditorActionStatus.InvalidArguments, actions.Execute(request).status);
            Assert.Equal(original, target.name);
            Assert.Equal(history, host.interactions.history.undoName);
        }
    }

    [Fact]
    public void RequestsRejectForeignIdentityDomainsAndPrecancellation()
    {
        using var otherFixture = new EditorHostTests();
        using InteractionFixture first = OpenInteractions(CreateOptions());
        using InteractionFixture other = OpenInteractions(otherFixture.CreateOptions());
        Assert.True(first.interactions.TryGetModule(out SceneEdits? edits));
        GameObject target = edits!.CreateGameObject(first.scenes.LoadNewSceneAdditive());
        EditorActionRequest request = first.interactions.CreateRequest("tests/request", "Changed", [EditorObjectReference.Capture(target)]);
        var foreign = new EditorActionRequest(request.action, request.argumentContract, request.ReadArguments(), request.targets);
        Assert.Equal(EditorActionStatus.TargetUnavailable, other.interactions.Execute(foreign).status);
        Assert.Equal(EditorActionStatus.Canceled, first.interactions.Execute(request, new CancellationToken(true)).status);
        Assert.NotEqual("Changed", target.name);
    }
}
