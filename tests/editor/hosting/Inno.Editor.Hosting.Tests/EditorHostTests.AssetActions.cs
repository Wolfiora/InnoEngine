using System.IO;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Hosting.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void AssetRenameUsesTheSharedActionAndHistoryWithoutBrowserPresentation()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out AssetEditingModule? edits));
        AssetFileEntry folder = edits!.CreateDirectory(AssetPath.Project(string.Empty));
        EditorObjectReference reference = EditorObjectReference.Capture(folder);
        int before = host.interactions.GetHistory().undoCount;
        EditorActionRequest invalid = host.interactions.CreateRequest(AssetActionIDs.C_RENAME, "../Outside", [reference]);
        Assert.False(host.interactions.Execute(invalid).succeeded);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        EditorActionRequest rename = host.interactions.CreateRequest(AssetActionIDs.C_RENAME, "Renamed", [reference]);
        EditorActionResult result = host.interactions.Execute(rename);
        Assert.True(result.succeeded, result.message);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "Renamed")));
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder")));
        Assert.False(Directory.Exists(Path.Combine(m_project, "Assets", "Renamed")));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "Renamed")));
        Assert.Equal(EditorActionStatus.NotFound, host.interactions.Execute(new EditorActionRequest("file-browser/rename-input")).status);
    }
}
