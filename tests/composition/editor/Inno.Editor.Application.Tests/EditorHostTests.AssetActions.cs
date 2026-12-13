using System.IO;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void AssetCreationMenusCaptureExplicitTemplateArgumentsWithoutABrowser()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out AssetEditingModule? edits));
        Assert.DoesNotContain(edits!.creationTemplates, template => template.id == "tests.action-text");
        var request = new AssetCreationRequest { template = "tests.action-text", directory = string.Empty };
        host.interactions.For("panel/asset.file-browser", string.Empty).Enqueue(AssetActionIDs.CREATE_ASSET, request);
        request.template = "tests.missing";
        host.Update(0);
        string path = Path.Combine(m_project, "Assets", "Action Text.txt");
        Assert.Equal("Created through the shared action.", File.ReadAllText(path));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.False(File.Exists(path));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal("Created through the shared action.", File.ReadAllText(path));
    }

    [Fact]
    public void FolderMoveAndExplicitDeletionShareTransactionalHistory()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionRequest folder = host.interactions.CreateRequest(AssetActionIDs.CREATE_FOLDER, string.Empty);
        EditorActionResult first = host.interactions.Execute(folder);
        EditorActionResult second = host.interactions.Execute(folder);
        Assert.True(first.succeeded, first.message);
        Assert.True(second.succeeded, second.message);
        EditorObjectReference source = Assert.Single(first.objects);
        EditorActionRequest move = host.interactions.CreateRequest(AssetActionIDs.MOVE, "New Folder 1", [source]);
        int before = host.interactions.GetHistory().undoCount;
        EditorActionResult moved = host.interactions.Execute(move);
        Assert.True(moved.succeeded, moved.message);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder 1", "New Folder")));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder")));
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Folder"), out AssetFileEntry restored)
        );
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Folder 1"), out AssetFileEntry destination)
        );
        host.interactions.SetSelection(destination);
        var delete = new EditorActionRequest(AssetActionIDs.DELETE, [new EditorObjectReference(restored)]);
        EditorActionResult removed = host.interactions.Execute(delete);
        Assert.True(removed.succeeded, removed.message);
        Assert.False(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder")));
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder 1")));
        Assert.Equal(destination.identity.persistentID, Assert.Single(host.interactions.GetSelection().references).persistentID);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(Directory.Exists(Path.Combine(m_project, "Assets", "New Folder")));
    }

    [Fact]
    public void AssetRenameUsesTheSharedActionAndHistoryWithoutBrowserPresentation()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out AssetEditingModule? edits));
        AssetFileEntry folder = edits!.CreateDirectory(new AssetPath(new AssetSourceID(), string.Empty));
        var reference = new EditorObjectReference(folder);
        int before = host.interactions.GetHistory().undoCount;
        EditorActionRequest invalid = host.interactions.CreateRequest(AssetActionIDs.RENAME, "../Outside", [reference]);
        Assert.False(host.interactions.Execute(invalid).succeeded);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        EditorActionRequest rename = host.interactions.CreateRequest(AssetActionIDs.RENAME, "Renamed", [reference]);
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
