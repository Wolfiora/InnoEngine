using System;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Rendering.Assets;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void MaterialAndPipelineDraftsRunWithoutPreviewServicesOrNativeUI()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out MaterialDocuments? materials));
        Assert.True(host.interactions.TryGetModule(out PipelineDocuments? pipelines));
        AssetSourceStore sources = host.project.assets.CreateSourceStore();
        var materialPath = new AssetPath(new AssetSourceID(), "Fixture.imaterial");
        var pipelinePath = new AssetPath(new AssetSourceID(), "Fixture.irenderpipeline");
        sources.Save(materialPath, sources.Encode(new MaterialAsset()), null);
        sources.Save(pipelinePath, sources.Encode(new RenderPipelineAsset { pipelineTypeId = "tests.draft" }), null);
        _ = host.project.assets.Import(materialPath);
        _ = host.project.assets.Import(pipelinePath);
        Assert.True(host.project.assets.TryGetInfo(materialPath, out AssetInfo? materialInfo));
        Assert.True(host.project.assets.TryGetInfo(pipelinePath, out AssetInfo? pipelineInfo));
        Assert.NotNull(materialInfo);
        Assert.NotNull(pipelineInfo);
        Guid materialID = materials!.Open(materialPath);
        Guid pipelineID = pipelines!.Open(pipelinePath);
        MaterialAsset material = materials.Read(materialID);
        material.SetKeyword("fixture", true);
        RenderPipelineAsset pipeline = pipelines.Read(pipelineID);
        pipeline.features = [new RenderFeatureConfiguration("tests.draft.feature", default, false)];
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Configure rendering sources").operationID;
        var materialEdit = new AssetDraftEdit
        {
            entries = [materials.CaptureAssignment(materialID, material, materials.GetRevision(materialID))]
        };
        var pipelineEdit = new AssetDraftEdit
        {
            entries = [pipelines.CaptureAssignment(pipelineID, pipeline, pipelines.GetRevision(pipelineID))]
        };
        Assert.True(client.Update(operation, host.interactions.CreateRequest(MaterialActionIDs.EDIT_DRAFT, materialEdit)).succeeded);
        Assert.True(client.Update(operation, host.interactions.CreateRequest(PipelineActionIDs.EDIT_DRAFT, pipelineEdit)).succeeded);
        Assert.True(client.Commit(operation).succeeded);
        Assert.Equal(1, host.interactions.GetHistory().undoCount);
        Assert.Contains("fixture", materials.Read(materialID).keywords);
        Assert.Single(pipelines.Read(pipelineID).features);
        Assert.Empty(sources.Decode<MaterialAsset>(sources.Read(materialPath).bytes).keywords);
        Assert.Empty(sources.Decode<RenderPipelineAsset>(sources.Read(pipelinePath).bytes).features);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Empty(materials.Read(materialID).keywords);
        Assert.Empty(pipelines.Read(pipelineID).features);
        Assert.True(host.interactions.history.Redo().succeeded);
        foreach (EditorDocumentSnapshot document in host.interactions.GetDocuments())
        {
            EditorActionRequest save = host.interactions.CreateRequest(EditorDocumentActionIDs.SAVE, document.documentID);
            Assert.True(host.interactions.Execute(save).succeeded);
        }
        Assert.Contains("fixture", sources.Decode<MaterialAsset>(sources.Read(materialPath).bytes).keywords);
        Assert.Single(sources.Decode<RenderPipelineAsset>(sources.Read(pipelinePath).bytes).features);
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
        );
    }
}
