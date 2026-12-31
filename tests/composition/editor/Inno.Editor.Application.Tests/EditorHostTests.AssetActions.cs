using System;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void WorkerTemplateReadsCurrentProjectInputsOnlyWhenInvoked()
    {
        string assets = Directory.CreateDirectory(Path.Combine(m_project, "Assets")).FullName;
        string preset = Path.Combine(assets, "Quest.editor.txt");
        File.WriteAllText(Path.Combine(assets, "Bonus.tests.txt"), "fixture");
        File.WriteAllText(Path.Combine(assets, "QuestTemplate.editor.cs"), """
            using System;
            using System.Text;
            using InnoEditor.Assets;
            using InnoEngine.Assets;

            [AssetCreationMenu("tests.quest", "Examples/Quest", ".txt", "New Quest")]
            public sealed class QuestTemplate : AssetCreationTemplate<TextAsset>
            {
                protected override TextAsset CreateAsset()
                {
                    var source = Assets.Load<TextAsset>(AssetPath.Project("Quest.editor.txt").WithCallerSource());
                    if (!ReferenceEquals(source, Assets.Load<TextAsset>(source.identity.persistentID))
                        || Assets.TryLoad<TextAsset>(AssetPath.Project("Bonus.tests.txt"), out _))
                    {
                        throw new InvalidOperationException("Incorrect editor asset scope.");
                    }
                    return new TextAsset(source.content);
                }

                public override byte[] Encode(
                    AssetCreationContext context,
                    AssetObject asset
                ) => Encoding.UTF8.GetBytes(((TextAsset)asset).content);
            }
            """);
        using InteractionFixture host = OpenInteractions(CreateOptions(), withScripting: true);
        Assert.True(host.interactions.TryGetModule(out IEditorScriptCompilation? scripting));
        IScriptCompilationTicket ticket = scripting!.RequestCompilation();
        bool completed = SpinWait.SpinUntil(() =>
        {
            host.Update(0.016f);
            return ticket.isCompleted;
        }, TimeSpan.FromMinutes(2));
        Assert.True(completed && ticket.state == ScriptCompilationTicketState.Succeeded, ticket.status);
        host.Update(0.016f);
        var request = new AssetCreationRequest { template = "tests.quest", directory = string.Empty };
        EditorActionRequest create = host.interactions.CreateRequest(AssetActionIDs.CREATE_ASSET, request);
        string first = Path.Combine(assets, "New Quest.txt");
        Assert.Contains(host.project.assets.templates, template => template.id == request.template);
        Assert.False(host.interactions.Execute(create).succeeded);
        Assert.False(File.Exists(first));
        File.WriteAllText(preset, "100");
        host.project.assets.Rescan();
        EditorActionResult created = host.interactions.Execute(create);
        Assert.True(created.succeeded, created.message);
        File.WriteAllText(preset, "200");
        host.project.assets.Rescan();
        EditorActionResult updated = host.interactions.Execute(create);
        Assert.True(updated.succeeded, updated.message);
        Assert.Equal("100", File.ReadAllText(first));
        Assert.Equal("200", File.ReadAllText(Path.Combine(assets, "New Quest 2.txt")));
    }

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
        Assert.True(host.project.assets.TryGetFileSystemEntry(AssetPath.Project("New Folder"), out AssetFileEntry restored));
        Assert.True(host.project.assets.TryGetFileSystemEntry(AssetPath.Project("New Folder 1"), out AssetFileEntry destination));
        host.interactions.SetSelection(destination);
        var delete = new EditorActionRequest(AssetActionIDs.DELETE, [EditorObjectReference.Capture(restored)]);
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
        AssetFileEntry folder = edits!.CreateDirectory(AssetPath.Project(string.Empty));
        EditorObjectReference reference = EditorObjectReference.Capture(folder);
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
        Assert.Equal(EditorActionStatus.NotFound, host.interactions.Execute(new EditorActionRequest("assets/rename-input")).status);
    }
}
