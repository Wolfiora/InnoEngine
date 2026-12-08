using System;
using System.Text.Json;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptDataAssetTests : ScriptingPipelineFixture
{
    [Fact]
    public void DiscoveredEditorDataAssetUsesSharedActionsHistoryAndScopedReferences()
    {
        m_fixture.Write("QuestSettings.editor.cs", """
            using System.Collections.Generic;
            using InnoEngine.Assets;
            using InnoEngine.Reflection;
            using InnoEngine.Serialization;

            [StableTypeID("7ca13abb-2858-4854-9a40-a60f30852249")]
            public sealed class QuestSettings : AssetObject
            {
                [SerializableProperty]
                public int[] rewards { get; set; } = [];

                [SerializableProperty]
                public Dictionary<string, int> limits { get; set; } = new();

                [SerializableProperty]
                public TextAsset? description { get; set; }
            }
            """);
        m_fixture.Write("Description.editor.txt", "quest description");
        m_fixture.Write("Fixture.tests.txt", "test fixture");
        m_fixture.Rescan();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting.state is EditorScriptCompilationState.Ready or EditorScriptCompilationState.Failed,
            () => scripting.progress.status,
            timeoutMilliseconds: 60_000
        );
        Assert.True(scripting.state == EditorScriptCompilationState.Ready, scripting.progress.status);
        EditorInteractions interactions = runtime.interactions;
        Assert.True(interactions.TryGetModule(out AssetEditingModule? assets));
        AssetCreationMenuAttribute template = Assert.Single(assets!.creationTemplates, item => item.menuPath == "Data/QuestSettings");
        Assert.Equal(".editor.iasset", template.extension);
        using IDisposable execution = m_fixture.editorSession.EnterExecutionScope();
        EditorActionResult creation = interactions.Execute(
            interactions.CreateRequest(
                AssetActionIDs.C_CREATE_ASSET,
                new AssetCreationRequest { directory = AssetPath.Project(string.Empty).ToString(), template = template.id }
            )
        );
        Assert.True(creation.succeeded, creation.message);
        AssetPath path = Assert.Single(m_fixture.assets.GetFileSystemEntries(), entry => entry.extension == ".iasset").assetPath;
        Assert.True(interactions.TryGetModule(out DataAssetDocuments? documents));
        Assert.NotNull(documents);
        Guid assetID = documents.Open(path);
        IAssetLookup editorLookup = m_fixture.assets.ForScope(AssetDeploymentScope.AuthoringOnly);
        IAssetLookup runtimeLookup = m_fixture.assets.ForScope(AssetDeploymentScope.Runtime);
        Assert.True(editorLookup.TryLoad<AssetObject>(path, out _));
        Assert.False(runtimeLookup.TryLoad<AssetObject>(path, out _));
        DataAssetProperty reference = Assert.Single(documents.Inspect(assetID).properties, item => item.name == "description");
        (AssetPath choicePath, string token) = Assert.Single(documents.GetReferenceChoices(path, reference.contracts[0].contract));
        Assert.Equal(AssetPath.Project("Description.editor.txt"), choicePath);
        Assert.True(m_fixture.assets.TryGetInfo(AssetPath.Project("Fixture.tests.txt"), out AssetInfo? fixtureInfo));
        Assert.NotNull(fixtureInfo);
        Assert.False(
            Edit("description", JsonSerializer.Serialize($"asset/{fixtureInfo.persistentID:D}/{fixtureInfo.stableAssetTypeID:D}")).succeeded
        );
        Assert.True(Edit("description", JsonSerializer.Serialize(token)).succeeded);
        Assert.True(Edit("rewards", "[10,20]").succeeded);
        Assert.True(Edit("limits", "{\"daily\":3}").succeeded);
        Assert.True(interactions.history.Undo().succeeded);
        Assert.Equal("{}", Read("limits"));
        Assert.True(interactions.history.Redo().succeeded);
        Assert.Equal("{\"daily\":3}", Read("limits"));
        Guid documentID = documents.Inspect(assetID).documentID;
        EditorActionResult saved = interactions.Execute(interactions.CreateRequest(EditorDocumentActionIDs.C_SAVE, documentID));
        Assert.True(saved.succeeded, saved.message);
        Assert.True(Edit("rewards", "[]").succeeded);
        EditorActionResult reverted = interactions.Execute(
            interactions.CreateRequest(EditorDocumentActionIDs.C_REVERT, new[] { documentID })
        );
        Assert.True(reverted.succeeded, reverted.message);
        Assert.Equal("[10,20]", Read("rewards"));

        string? Read(string property)
            => Assert.Single(documents.Inspect(assetID).properties, item => item.name == property).json;

        EditorActionResult Edit(
            string property,
            string json
        ) => interactions.Execute(
            interactions.CreateRequest(
                AssetActionIDs.C_EDIT_DATA_PROPERTY,
                new DataAssetPropertyEdit
                {
                    assetID = assetID,
                    revision = documents.Inspect(assetID).revision,
                    property = property,
                    json = json
                }
            )
        );
    }
}
