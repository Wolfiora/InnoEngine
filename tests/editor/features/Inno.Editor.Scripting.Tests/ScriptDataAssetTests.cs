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
    public void ReferenceChoicesKeepPrimaryAndContributedChildDistinct()
    {
        m_fixture.Write("TextChildren.editor.cs", """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using InnoEditor.Assets;
            using InnoEngine.Assets;
            using InnoEngine.Reflection;

            [StableTypeID("9b5ff4f9-9094-4e4f-b60e-82fbd8bcb46a")]
            public sealed class TextChild : AssetObject {}

            [AssetChildContributor("tests.reference-choices")]
            public sealed class TextChildren : AssetChildContributor<TextAsset>
            {
                protected override ValueTask ContributeAsync(
                    AssetChildContext context,
                    IAssetChildWriter children,
                    CancellationToken cancellationToken
                ) {
                    children.Add(
                        new Guid("f673e4a7-40b7-4709-aab5-6cd2e9ec5555"),
                        new TextChild(),
                        new AssetChildPresentation("Preview"),
                        deploymentScope: AssetDeploymentScope.AuthoringOnly
                    );
                    return ValueTask.CompletedTask;
                }
            }
            """);
        m_fixture.Write("Source.txt", "source");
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
        Assert.True(runtime.interactions.TryGetModule(out AssetEditingModule? assets));
        var path = new AssetPath(new AssetSourceID(), "Source.txt");
        Assert.True(m_fixture.assets.TryGetPersistentID(path, out Guid primaryID));
        AssetChildInfo child = Assert.Single(m_fixture.assets.GetChildren(primaryID));
        AssetReferenceChoice runtimeChoice = Assert.Single(
            assets!.GetReferenceChoices(typeof(AssetObject), AssetDeploymentScope.Runtime),
            choice => choice.path == path
        );
        Assert.Equal(primaryID, runtimeChoice.persistentID);
        AssetReferenceChoice editorChild = Assert.Single(
            assets.GetReferenceChoices(typeof(AssetObject), AssetDeploymentScope.AuthoringOnly),
            choice => choice.persistentID == child.persistentID
        );
        Assert.Equal(path, editorChild.path);
        Assert.Equal("Source.txt › Preview", editorChild.label);
        Assert.Equal($"asset/{child.persistentID:D}/{child.stableTypeID:D}", editorChild.token);
    }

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
                new AssetCreationRequest { directory = new AssetPath(new AssetSourceID(), string.Empty).ToString(), template = template.id }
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
        AssetReferenceChoice choice = Assert.Single(documents.GetReferenceChoices(path, reference.contracts[0].contract));
        (AssetPath choicePath, string token) = (choice.path, choice.token);
        Assert.Equal(new AssetPath(new AssetSourceID(), "Description.editor.txt"), choicePath);
        Assert.Empty(assets.GetReferenceChoices(typeof(TextAsset), AssetDeploymentScope.Runtime));
        Assert.Empty(
            assets.GetReferenceChoices(
                typeof(TextAsset),
                AssetDeploymentScope.AuthoringOnly,
                new AssetPath(new AssetSourceID(), "Owner.iasset")
            )
        );
        Assert.Equal(
            choice,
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
        Assert.True(m_fixture.assets.TryGetInfo(new AssetPath(new AssetSourceID(), "Fixture.tests.txt"), out AssetInfo? fixtureInfo));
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
