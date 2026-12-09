using System;
using System.Text.Json;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;
using Inno.Editor.Settings;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptDataAssetTests : ScriptingPipelineFixture
{
    [Fact]
    public void DiscoveredEditorDataAssetUsesSharedActionsHistoryAndScopedReferences()
    {
        m_fixture.Write("QuestSettings.editor.cs", """
            using System.Collections.Generic;
            using InnoEditor.Assets;
            using InnoEditor.Core;
            using InnoEditor.Interactions;
            using InnoEditor.Settings;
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

            [EditorInspector(typeof(QuestSettings))]
            public sealed class QuestInspector : EditorInspector
            {
                protected override void BuildContent(
                    EditorPanelContent content,
                    EditorInspectorTarget target,
                    EditorContext context
                ) {
                    DataAssetInspection draft = context.modules.Get<DataAssetDocuments>().Inspect(target.assetID);
                    foreach (DataAssetProperty property in draft.properties)
                    {
                        if (property.name == "rewards")
                        {
                            content.AddLabel(property.json ?? "Unavailable");
                        }
                    }
                    content.AddButton("Reset Rewards", () => context.actions.Execute(
                        context.actions.CreateRequest(AssetActionIDs.EDIT_DATA_PROPERTY, new DataAssetPropertyEdit
                        {
                            assetID = target.assetID,
                            revision = draft.revision,
                            property = "rewards",
                            json = "[]"
                        })
                    ));
                }
            }

            [EditorSettingPath("Editor/Quest/Description")]
            public sealed class QuestDescriptionSetting : EditorSetting
            {
                public override EditorSettingObject defaultValue => new();

                protected override void BuildContent(EditorPanelContent content, EditorSettingObject setting)
                    => content.AddAssetReference<TextAsset>(
                        "Description",
                        setting.GetAsString("description"),
                        token => setting.SetAsString("description", token)
                    );
            }

            [EditorPanel("quest.references", "Quest References", defaultOpen: true)]
            public sealed class QuestReferencesPanel : EditorContentPanel
            {
                protected override void BuildContent(EditorPanelContent content, EditorContext context)
                    => content.AddAssetReference<TextAsset>("Description", null, _ => { });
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
        IEditorInteractionHost interactions = runtime.interactions;
        Assert.True(interactions.TryGetModule(out AssetEditingModule? assets));
        AssetCreationMenuAttribute template = Assert.Single(assets!.creationTemplates, item => item.menuPath == "Data/QuestSettings");
        Assert.Equal(".editor.iasset", template.extension);
        using IDisposable execution = m_fixture.editorSession.EnterExecutionScope();
        EditorActionResult creation = interactions.Execute(
            interactions.CreateRequest(
                AssetActionIDs.CREATE_ASSET,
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
        Assert.Empty(assets.GetReferenceChoices(typeof(TextAsset), AssetDeploymentScope.Runtime));
        Assert.Empty(assets.GetReferenceChoices(typeof(TextAsset), AssetDeploymentScope.AuthoringOnly, AssetPath.Project("Owner.iasset")));
        Assert.Equal(
            (choicePath, token),
            Assert.Single(assets.GetReferenceChoices(typeof(TextAsset), AssetDeploymentScope.AuthoringOnly))
        );
        Assert.True(interactions.TryGetModule(out EditorSettings? settings));
        Assert.NotNull(settings);
        EditorSetting definition = Assert.Single(settings.definitions, item => item.path == "Editor/Quest/Description");
        EditorSettingObject draft = definition.defaultValue;
        var content = new EditorPanelContent();
        definition.DescribeContent(content, draft);
        content.Complete();
        Action<string?>? select = null;
        content.Present(
            _ => throw new InvalidOperationException("Unexpected label."),
            (
                _,
                _
            ) => throw new InvalidOperationException("Unexpected button."),
            (
                label,
                type,
                owner,
                current,
                change
            ) =>
            {
                Assert.Equal("Description", label);
                Assert.Equal(typeof(TextAsset), type);
                Assert.Null(owner);
                Assert.Null(current);
                select = change;
            }
        );
        Assert.NotNull(select);
        select(token);
        Assert.Null(draft.GetAsString("description"));
        content.Advance();
        Assert.Equal(token, draft.GetAsString("description"));
        select(null);
        content.Advance();
        Assert.Null(draft.GetAsString("description"));
        content.Retire();
        select(token);
        content.Advance();
        Assert.Null(draft.GetAsString("description"));
        EditorPanelExtension panel = Assert.Single(runtime.panels, item => item.id == "quest.references");
        Assert.True(panel.isOpen);
        Assert.True(panel.Draw(runtime.context));
        Assert.True(
            panel.TryPresent<EditorContentPanel>(view =>
            {
                EditorPanelContent panelContent = Assert.IsType<EditorPanelContent>(view.content);
                int fields = 0;
                panelContent.Present(
                    _ => {},
                    (
                        _,
                        _
                    ) => {},
                    (
                        label,
                        type,
                        _,
                        _,
                        _
                    ) =>
                    {
                        Assert.Equal("Description", label);
                        Assert.Equal(typeof(TextAsset), type);
                        fields++;
                    }
                );
                Assert.Equal(1, fields);
            })
        );
        Assert.True(m_fixture.assets.TryGetInfo(AssetPath.Project("Fixture.tests.txt"), out AssetInfo? fixtureInfo));
        Assert.NotNull(fixtureInfo);
        Assert.False(
            Edit("description", JsonSerializer.Serialize($"asset/{fixtureInfo.persistentID:D}/{fixtureInfo.stableAssetTypeID:D}")).succeeded
        );
        Assert.True(Edit("description", JsonSerializer.Serialize(token)).succeeded);
        Assert.Equal(JsonSerializer.Serialize(token), Read("description"));
        Assert.True(Edit("rewards", "[10,20]").succeeded);
        Assert.True(Edit("limits", "{\"daily\":3}").succeeded);
        Assert.True(interactions.history.Undo().succeeded);
        Assert.Equal("{}", Read("limits"));
        Assert.True(interactions.history.Redo().succeeded);
        Assert.Equal("{\"daily\":3}", Read("limits"));
        Guid documentID = documents.Inspect(assetID).documentID;
        EditorActionResult saved = interactions.Execute(interactions.CreateRequest(EditorDocumentActionIDs.SAVE, documentID));
        Assert.True(saved.succeeded, saved.message);
        Assert.Equal(JsonSerializer.Serialize(token), Read("description"));
        DataAssetInspection inspected = documents.Inspect(assetID);
        var target = new EditorInspectorTarget(assetPath: path, documentID: documentID, assetID: assetID, revision: inspected.revision);
        Type assetType = Assert.IsAssignableFrom<Type>(inspected.assetType);
        EditorPanelContent inspector = Assert.IsType<EditorPanelContent>(interactions.OpenInspector(assetType, target, () => true));
        Action? resetRewards = null;
        inspector.Present(
            text => Assert.Equal("[10,20]", text),
            (
                label,
                activate
            ) =>
            {
                Assert.Equal("Reset Rewards", label);
                resetRewards = activate;
            }
        );
        Assert.NotNull(resetRewards);
        resetRewards();
        Assert.True(interactions.AdvancePropertyDrawer(inspector));
        interactions.ClosePropertyDrawer(inspector);
        Assert.Equal("[]", Read("rewards"));
        EditorActionResult reverted = interactions.Execute(
            interactions.CreateRequest(EditorDocumentActionIDs.REVERT, new[] { documentID })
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
                AssetActionIDs.EDIT_DATA_PROPERTY,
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
