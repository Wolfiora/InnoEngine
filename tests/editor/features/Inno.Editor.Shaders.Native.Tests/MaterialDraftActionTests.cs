using System;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Assets;

using EngineColor = Inno.Core.Mathematics.Color;

namespace Inno.Editor.Shaders.Native.Tests;

public sealed class MaterialDraftActionTests : ShaderEditorFixture
{
    [Fact]
    public void ExplicitDraftRequestsCopyDataRejectStaleRevisionsAndDoNotPublish()
    {
        (AssetPath path, ShaderPropertyID property) = CreateMaterial();
        MaterialDocuments documents = Assert.IsType<MaterialDocuments>(m_sink.materials);
        Guid id = documents.Open(path);
        AssetSourceStore sources = m_assets.CreateSourceStore();
        byte[] before = sources.Read(path).bytes;
        MaterialAsset canonical = m_assets.Load<MaterialAsset>(path);
        MaterialAsset candidate = documents.Read(id);
        candidate.Set(property, MaterialValue.FromColor(new EngineColor(0.4f, 1, 1, 1)));
        AssetDraftAssignment assignment = documents.CaptureAssignment(id, candidate, documents.GetRevision(id));
        EditorActionRequest request = Request(assignment);
        Array.Clear(assignment.data);
        Assert.True(m_runtime.interactions.Execute(request).succeeded);
        Assert.True(documents.Read(id).TryGet(property, out MaterialValue value));
        Assert.Equal(0.4f, value.vector.x);
        Assert.False(canonical.TryGet(property, out _));
        Assert.Equal(before, sources.Read(path).bytes);
        Assert.Equal(EditorActionStatus.Conflict, m_runtime.interactions.Execute(request).status);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.False(documents.Read(id).TryGet(property, out _));
        Assert.Equal(EditorActionStatus.Conflict, m_runtime.interactions.Execute(request).status);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(documents.Read(id).TryGet(property, out value));
        Assert.Equal(0.4f, value.vector.x);
    }

    [Fact]
    public void BatchRejectsInvalidLaterCandidateWithoutPublishingEarlierCandidate()
    {
        (AssetPath path, ShaderPropertyID property) = CreateMaterial();
        MaterialDocuments documents = Assert.IsType<MaterialDocuments>(m_sink.materials);
        AssetSourceStore sources = m_assets.CreateSourceStore();
        AssetPath secondPath = AssetPath.Project("Second.imaterial");
        sources.Save(secondPath, sources.Read(path).bytes, null);
        Assert.True(m_assets.Import(secondPath));
        Guid first = documents.Open(path);
        Guid second = documents.Open(secondPath);
        MaterialAsset candidate = documents.Read(first);
        candidate.Set(property, MaterialValue.FromColor(new EngineColor(0.8f, 1, 1, 1)));
        AssetDraftAssignment valid = documents.CaptureAssignment(first, candidate, documents.GetRevision(first));
        AssetDraftAssignment invalid = documents.CaptureAssignment(second, candidate, documents.GetRevision(second));
        invalid.data = [1, 2, 3];
        Assert.False(m_runtime.interactions.Execute(Request(valid, invalid)).succeeded);
        Assert.False(documents.Read(first).TryGet(property, out _));
        Assert.False(documents.Read(second).TryGet(property, out _));
        Assert.False(m_runtime.interactions.history.canUndo);
        Assert.Equal(EditorActionStatus.InvalidArguments, m_runtime.interactions.Execute(Request(valid, valid)).status);
        invalid = documents.CaptureAssignment(second, candidate, documents.GetRevision(second));
        invalid.revision = Guid.NewGuid();
        Assert.Equal(EditorActionStatus.Conflict, m_runtime.interactions.Execute(Request(valid, invalid)).status);
        Assert.False(documents.Read(first).TryGet(property, out _));
    }

    [Fact]
    public void ClientOwnsDraftEditsAndCancellationRestoresTheWholeOperation()
    {
        (AssetPath path, ShaderPropertyID property) = CreateMaterial();
        MaterialDocuments documents = Assert.IsType<MaterialDocuments>(m_sink.materials);
        Guid id = documents.Open(path);
        using EditorActionClient client = m_runtime.interactions.CreateClient();
        using EditorActionClient other = m_runtime.interactions.CreateClient();
        EditorActionResult operation = client.BeginEdit("Edit Material");
        Assert.Equal(EditorActionStatus.Running, operation.status);
        MaterialAsset candidate = documents.Read(id);
        candidate.Set(property, MaterialValue.FromColor(new EngineColor(0.5f, 1, 1, 1)));
        EditorActionRequest request = Request(documents.CaptureAssignment(id, candidate, documents.GetRevision(id)));
        Assert.Equal(EditorActionStatus.Conflict, other.Execute(request).status);
        Assert.True(client.Update(operation.operationID, request).succeeded);
        request = Request(documents.CaptureAssignment(id, candidate, documents.GetRevision(id)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(EditorActionStatus.Canceled, client.Update(operation.operationID, request, cancellation.Token).status);
        Assert.False(documents.Read(id).TryGet(property, out _));
        Assert.False(m_runtime.interactions.history.canUndo);
        Assert.Equal(EditorActionStatus.Conflict, other.Execute(request).status);
        Guid documentID = documents.OpenDraft(path).documentID;
        Assert.True(m_runtime.interactions.documents.Close(documentID, EditorDocumentCloseMode.Discard));
        documents.Open(path);
        Assert.False(m_runtime.interactions.Execute(request).succeeded);
        Assert.False(documents.Read(id).TryGet(property, out _));
    }

    [Fact]
    public void RevertingMultipleDocumentsUsesOneUndoAndCompensatesLaterFailure()
    {
        (AssetPath path, ShaderPropertyID property) = CreateMaterial();
        MaterialDocuments documents = Assert.IsType<MaterialDocuments>(m_sink.materials);
        AssetSourceStore sources = m_assets.CreateSourceStore();
        AssetPath secondPath = AssetPath.Project("Second.imaterial");
        byte[] original = sources.Read(path).bytes;
        sources.Save(secondPath, original, null);
        Assert.True(m_assets.Import(secondPath));
        Guid first = documents.Open(path);
        Guid second = documents.Open(secondPath);
        Guid[] documentIDs = [documents.OpenDraft(path).documentID, documents.OpenDraft(secondPath).documentID];
        MaterialAsset candidate = documents.Read(first);
        candidate.Set(property, MaterialValue.FromColor(new EngineColor(0.8f, 1, 1, 1)));
        EditorActionRequest edit = Request(
            documents.CaptureAssignment(first, candidate, documents.GetRevision(first)),
            documents.CaptureAssignment(second, candidate, documents.GetRevision(second))
        );
        Assert.True(m_runtime.interactions.Execute(edit).succeeded);
        EditorActionRequest revert = m_runtime.interactions.CreateRequest(EditorDocumentActionIDs.C_REVERT, documentIDs);
        Assert.True(m_runtime.interactions.Query(revert).canExecute);
        Assert.True(m_runtime.interactions.Execute(revert).succeeded);
        Assert.False(documents.Read(first).TryGet(property, out _));
        Assert.False(documents.Read(second).TryGet(property, out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(documents.Read(first).TryGet(property, out _));
        Assert.True(documents.Read(second).TryGet(property, out _));
        Assert.Equal(original, sources.Read(path).bytes);
        File.Delete(Path.Combine(m_root, "Assets", secondPath.localPath));
        Assert.False(m_runtime.interactions.Execute(revert).succeeded);
        Assert.True(documents.Read(first).TryGet(property, out _));
        Assert.True(documents.Read(second).TryGet(property, out _));
        Assert.True(documents.OpenDraft(path).isDirty);
        Assert.True(m_runtime.interactions.history.canRedo);
        EditorActionRequest save = m_runtime.interactions.CreateRequest(EditorDocumentActionIDs.C_SAVE, documentIDs[0]);
        Assert.True(m_runtime.interactions.Execute(save).succeeded);
        Assert.True(sources.Decode<MaterialAsset>(sources.Read(path).bytes).TryGet(property, out _));
    }

    [Fact]
    public void RestorationInsideClientEditDoesNotPrepareOrCommitItsOwner()
    {
        (AssetPath path, ShaderPropertyID property) = CreateMaterial();
        MaterialDocuments documents = Assert.IsType<MaterialDocuments>(m_sink.materials);
        Guid id = documents.Open(path);
        MaterialAsset candidate = documents.Read(id);
        candidate.Set(property, MaterialValue.FromColor(new EngineColor(0.8f, 1, 1, 1)));
        EditorActionRequest edit = Request(documents.CaptureAssignment(id, candidate, documents.GetRevision(id)));
        Assert.True(m_runtime.interactions.Execute(edit).succeeded);
        using EditorActionClient client = m_runtime.interactions.CreateClient();
        Guid operation = client.BeginEdit("Restore Material").operationID;
        using Inno.Core.Events.EventHub events = m_runtime.interactions.events.CreateHub();
        int preparations = 0;
        events.Listen<EditorOperationPreparingEvent>(_ => preparations++);
        Guid[] ids = [documents.OpenDraft(path).documentID];
        EditorActionRequest revert = m_runtime.interactions.CreateRequest(EditorDocumentActionIDs.C_REVERT, ids);
        Assert.True(client.Update(operation, revert).succeeded);
        Assert.Equal(0, preparations);
        Assert.Equal(EditorActionStatus.Running, client.GetOperation(operation).status);
        Assert.False(documents.Read(id).TryGet(property, out _));
        Assert.True(client.Cancel(operation).succeeded);
        Assert.True(documents.Read(id).TryGet(property, out _));
        Assert.Equal(0, preparations);
        operation = client.BeginEdit("Do not save an unfinished edit").operationID;
        EditorActionRequest save = m_runtime.interactions.CreateRequest(EditorDocumentActionIDs.C_SAVE, ids[0]);
        Assert.Equal(EditorActionStatus.Unavailable, client.Update(operation, save).status);
    }

    private EditorActionRequest Request(params AssetDraftAssignment[] entries)
        => m_runtime.interactions.CreateRequest(MaterialActionIDs.C_EDIT_DRAFT, new AssetDraftEdit { entries = entries });
}
