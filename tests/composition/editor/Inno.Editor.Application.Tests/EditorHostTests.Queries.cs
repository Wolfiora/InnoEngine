using System;
using System.Linq;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SelectionAndHistoryQueriesRetainTheirCapturedState()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameObject target = edits!.CreateGameObject(host.scenes.LoadNewSceneAdditive());
        host.interactions.SetSelection(target);
        IEditorQueries queries = host.interactions;
        EditorSelectionSnapshot selection = queries.GetSelection();
        EditorHistorySnapshot history = queries.GetHistory();
        long residentBytes = host.interactions.history.residentBytes;
        long diskBytes = host.interactions.history.diskBytes;
        EditorActionRequest request = host.interactions.CreateRequest("tests/request", "Changed", selection.references);
        Assert.True(host.interactions.Query(request).canExecute);
        Assert.Equal(history.undoCount, queries.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(request).succeeded);
        Assert.Equal(history.undoCount + 1, queries.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(history.undoCount, queries.GetHistory().undoCount);
        Assert.Equal(1, queries.GetHistory().redoCount);
        Assert.Equal(0, history.redoCount);
        Assert.Equal(residentBytes, history.residentBytes);
        Assert.Equal(diskBytes, history.diskBytes);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal("Changed", target.name);
        host.interactions.SetSelection(null);
        Assert.Empty(queries.GetSelection().references);
        Assert.True(queries.GetSelection().version > selection.version);
        Assert.Equal(target.identity.persistentID, Assert.Single(selection.references).persistentID);
        Assert.Equal(selection.references[0], selection.primaryReference);
    }

    [Fact]
    public void DocumentQueriesOwnValuesAndPageWithoutOpeningOrSaving()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using IDisposable registration = host.interactions.documents.RegisterProvider(new QueryDocumentProvider());
        EditorDocumentContext document = host.interactions.documents.Open("Assets/First.query", Guid.NewGuid());
        document.SetViewParameter("zoom", "1");
        IEditorQueries queries = host.interactions;
        EditorDocumentSnapshot captured = Assert.Single(queries.GetDocuments());
        Assert.False(captured.isDirty);
        host.interactions.documents.SetDirty(document.documentID);
        document.SetViewParameter("zoom", "2");
        Assert.True(host.interactions.documents.UpdateAssetPath(document.documentID, "Assets/Renamed.query"));
        Assert.Equal("Assets/First.query", captured.assetPath);
        Assert.Equal("1", captured.viewParameters["zoom"]);
        Assert.False(captured.isDirty);
        Assert.True(Assert.Single(queries.GetDocuments()).isDirty);
        Assert.Empty(queries.GetDocuments(offset: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetDocuments(count: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetDocuments(offset: -1));
        registration.Dispose();
        Assert.False(Assert.Single(queries.GetDocuments()).isProviderAvailable);
        Assert.True(captured.isProviderAvailable);
    }

    [Fact]
    public void ActionDiagnosticsStayWithTheirHostDespiteAnotherAmbientHost()
    {
        using var otherFixture = new EditorHostTests();
        using InteractionFixture first = OpenInteractions(CreateOptions());
        using InteractionFixture other = OpenInteractions(otherFixture.CreateOptions());
        var request = new EditorActionRequest("tests/query-failure");
        EditorActionResult result = first.interactions.Execute(request);
        Assert.Equal(EditorActionStatus.Failed, result.status);
        EditorDiagnosticSnapshot captured = Assert.Single(
            first.interactions.GetDiagnostics().Where(entry => entry.sourceID == "editor.action/tests/query-failure")
        );
        Assert.Same(result.diagnostic, captured.diagnostic);
        Assert.DoesNotContain(other.interactions.GetDiagnostics(), entry => entry.sourceID == captured.sourceID);
        Assert.Empty(first.interactions.GetDiagnostics(offset: 1000));
    }

    [Fact]
    public void DocumentActionsRejectMissingOrUnsupportedRestorationWithoutOpeningDocuments()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using IDisposable registration = host.interactions.documents.RegisterProvider(new QueryDocumentProvider());
        EditorDocumentContext document = host.interactions.documents.Open("Assets/First.query", Guid.NewGuid());
        Guid[] ids = [document.documentID];
        EditorActionRequest revert = host.interactions.CreateRequest(EditorDocumentActionIDs.REVERT, ids);
        Assert.False(host.interactions.Query(revert).canExecute);
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(revert).status);
        Assert.True(host.interactions.documents.Close(document.documentID, EditorDocumentCloseMode.Discard));
        EditorActionRequest save = host.interactions.CreateRequest(EditorDocumentActionIDs.SAVE, document.documentID);
        Assert.False(host.interactions.Query(save).canExecute);
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(save).status);
        Assert.Empty(host.interactions.GetDocuments());
        Assert.False(host.interactions.history.canUndo);
    }

    private sealed class QueryDocumentProvider : EditorDocumentProvider
    {
        public override bool supportsRevert => false;

        public override string id => "tests.query";

        public override bool Revert(EditorDocumentContext context) => false;

        public override bool CanOpen(string assetPath) => assetPath.EndsWith(".query", StringComparison.Ordinal);

        public override bool Save(EditorDocumentContext context) => throw new InvalidOperationException("Queries must not save.");
    }
}
