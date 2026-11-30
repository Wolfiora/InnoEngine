using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SceneQueriesReadPreviewWorldsWithoutAdmittingAuthoringEdits()
    {
        List<EventInputSource> inputs = [];
        using EditorHost host = EditorHost.Open(CreateOptions(previews: PreviewComposition(inputs.Add)));
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene source = host.session.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient client = host.interactions.CreateClient();
        EditorActionResult started = StartPreview(host, client, source, 5);
        EditorObjectReference preview = Assert.Single(started.objects);
        Assert.NotEqual(EditorObjectReference.Capture(source), preview);
        SceneObjectSnapshot system = Assert.Single(queries!.GetSystems(preview));
        Assert.False(system.isEditable);
        Assert.Equal(preview, system.scene);
        Assert.Single(queries.GetSystems(EditorObjectReference.Capture(source)));
        Assert.True(client.Execute(new EditorActionRequest("preview/step", started.objects)).succeeded);
        ScenePropertySnapshot[] properties = queries.GetProperties(system.reference).ToArray();
        Assert.Equal("6", properties.Single(property => property.inspection.name == "count").json);
        EditorActionResult created = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [preview]));
        Assert.False(created.succeeded);
        Assert.Empty(ResolvePreview(host, started).GetObjects());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        client.Dispose();
        Assert.Throws<ArgumentException>(() => queries.GetSystems(preview));
    }
}
