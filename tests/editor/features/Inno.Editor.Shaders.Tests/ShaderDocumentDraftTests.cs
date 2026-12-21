using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Xunit;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

using EngineColor = Inno.Core.Mathematics.Color;

namespace Inno.Editor.Shaders.Tests;

public sealed class ShaderDocumentDraftTests : ShaderEditorFixture
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly GraphDocumentCodec m_graphCodec = new();

    [Fact]
    public void ExplicitShaderOpenLoadsTheDocumentWithoutChangingSelection()
    {
        AssetFileEntry entry = Create("Action Open.ishader");
        ShaderAsset asset = m_assets.Load<ShaderAsset>(AssetID(entry));
        var request = new EditorActionRequest("editor/open", [EditorObjectReference.Capture(asset)]);
        EditorActionResult opened = m_runtime.interactions.Execute(request);
        Assert.True(opened.succeeded, opened.message);
        m_runtime.Update(new EditorFrame(1f / 60, 0, true));
        Assert.Single(m_runtime.interactions.documents.documents);
        Assert.Null(m_runtime.interactions.selection.selectedTarget);
    }

    [Fact]
    public void SourceSettingsUndoRedoRestoresValidAndInvalidImportStates()
    {
        AssetPath path = CreateFunction();
        Assert.True(m_runtime.interactions.TryGetModule(out AssetImportSettingsEdits? edits));
        Assert.True(m_assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        EditorInteraction interaction = m_runtime.interactions.For("test/import-settings", entry);
        AssetImportSettingsSnapshot before = m_assets.GetImportSettings(path);
        ShaderSourceImportSettings settings = Assert.IsType<ShaderSourceImportSettings>(before.value);
        settings.exports = ["MissingFunction"];
        AssetImportSettingsRequest request = edits!.CaptureRequest(settings, before.fingerprint);
        EditorActionResult result = interaction.Execute(AssetActionIDs.IMPORT_SETTINGS, request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal("false", result.values["imported"]);
        Assert.Equal(EditorActionStatus.Conflict, interaction.Execute(AssetActionIDs.IMPORT_SETTINGS, request).status);
        Assert.Equal(
            "MissingFunction",
            Assert.Single(Assert.IsType<ShaderSourceImportSettings>(m_assets.GetImportSettings(path).value).exports)
        );
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal("Evaluate", Assert.Single(Assert.IsType<ShaderSourceImportSettings>(m_assets.GetImportSettings(path).value).exports));
        Assert.True(m_assets.TryGetInfo(path, out AssetInfo? info));
        Assert.Equal(AssetImportStatus.Imported, info!.status);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(
            "MissingFunction",
            Assert.Single(Assert.IsType<ShaderSourceImportSettings>(m_assets.GetImportSettings(path).value).exports)
        );
    }

    [Fact]
    public void SourceSettingsUndoRefusesToOverwriteAnExternalSidecarEdit()
    {
        AssetPath path = CreateFunction();
        Assert.True(m_runtime.interactions.TryGetModule(out AssetImportSettingsEdits? edits));
        Assert.True(m_assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        EditorInteraction interaction = m_runtime.interactions.For("test/import-settings", entry);
        AssetImportSettingsSnapshot before = m_assets.GetImportSettings(path);
        ShaderSourceImportSettings settings = Assert.IsType<ShaderSourceImportSettings>(before.value);
        settings.exports = ["MissingFunction"];
        EditorActionResult result = interaction.Execute(
            AssetActionIDs.IMPORT_SETTINGS,
            edits!.CaptureRequest(settings, before.fingerprint)
        );
        Assert.True(result.succeeded, result.message);
        AssetImportSettingsSnapshot current = m_assets.GetImportSettings(path);
        ShaderSourceImportSettings external = Assert.IsType<ShaderSourceImportSettings>(current.value);
        external.exports = ["ExternalFunction"];
        _ = m_assets.SaveImportSettings(path, external, current.fingerprint);
        Assert.False(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(
            "ExternalFunction",
            Assert.Single(Assert.IsType<ShaderSourceImportSettings>(m_assets.GetImportSettings(path).value).exports)
        );
    }

    [Fact]
    public void SeparateMovesAndUndoRedoRemainDraftsUntilExplicitSave()
    {
        AssetFileEntry entry = Create("Moves.ishader");
        SelectAndOpen(entry);
        GraphDocumentController graph = Controller(entry);
        GraphNodeID node = graph.document.nodes[0].id;
        GraphPosition original = graph.document.nodes[0].position;
        graph.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [node] = new(111, 222) });
        Tick();
        Assert.Equal(original, ReadPosition(entry, node));
        Assert.True(Assert.Single(m_runtime.interactions.documents.documents).isDirty);
        graph.MoveNodes(new Dictionary<GraphNodeID, GraphPosition> { [node] = new(333, 444) });
        Tick();
        Assert.Equal(original, ReadPosition(entry, node));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Tick();
        Assert.Equal(new GraphPosition(111, 222), graph.document.FindNode(node)!.position);
        Assert.Equal(original, ReadPosition(entry, node));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Tick();
        Assert.Equal(original, ReadPosition(entry, node));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Tick();
        Assert.Equal(new GraphPosition(111, 222), graph.document.FindNode(node)!.position);
        Assert.Equal(original, ReadPosition(entry, node));
        Assert.True(
            m_runtime.interactions.Execute(
                m_runtime.interactions.CreateRequest(
                    EditorDocumentActionIDs.SAVE,
                    Assert.Single(m_runtime.interactions.documents.documents).documentID
                )
            ).accepted
        );
        Assert.Equal(new GraphPosition(111, 222), ReadPosition(entry, node));
        Assert.False(Assert.Single(m_runtime.interactions.documents.documents).isDirty);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Tick();
        Assert.Equal(original, graph.document.FindNode(node)!.position);
        Assert.Equal(new GraphPosition(111, 222), ReadPosition(entry, node));
    }

    [Fact]
    public void SwitchingSelectionKeepsAnInvalidDraftAndExplicitCloseSavePersistsIt()
    {
        AssetFileEntry first = Create("Incomplete.ishader");
        AssetFileEntry second = Create("Other.ishader");
        SelectAndOpen(first);
        GraphNodeID missing = Controller(first).AddNode("tests.uninstalled.node", new GraphPosition(32, 64));
        Tick();
        SelectAndOpen(second);
        Assert.Null(m_source.Read(first.assetPath).document.FindNode(missing));
        Assert.NotNull(Controller(first).document.FindNode(missing));
        EditorDocumentContext firstDocument = m_runtime.interactions.documents.documents.Single(value => value.assetID == AssetID(first));
        Assert.True(m_runtime.interactions.documents.Close(firstDocument.documentID, EditorDocumentCloseMode.Save));
        SelectAndOpen(first);
        Assert.NotNull(Controller(first).document.FindNode(missing));
    }

    [Fact]
    [Trait("Acceptance", "Lifecycle")]
    public void ReopenedShaderDocumentsRetireTheirGraphOwners()
    {
        AssetFileEntry entry = Create("Lifecycle.ishader");
        byte[] source = File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath));
        for (int iteration = 0; iteration < 2; iteration++)
        {
            SelectAndOpen(entry);
            GraphDocumentController controller = Controller(entry);
            controller.AddNode("missing.lifecycle", new GraphPosition(iteration, iteration));
            Tick();
            EditorDocumentContext document = Assert.Single(m_runtime.interactions.documents.documents);
            Assert.True(m_runtime.interactions.documents.Close(document.documentID, EditorDocumentCloseMode.Discard));
            Assert.Empty(m_runtime.interactions.documents.documents);
            Assert.False(controller.isAvailable);
            Assert.False(m_sink.graphs!.TryOpenDocument(AssetID(entry), m_runtime.interactions.history, out _));
        }
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath)));
    }

    [Fact]
    public void ExternalSourceConflictKeepsBothDiskAndUnsavedRecovery()
    {
        AssetFileEntry entry = Create("Conflict.ishader");
        SelectAndOpen(entry);
        GraphNodeID pending = Controller(entry).AddNode("tests.unsaved", new GraphPosition(40, 50));
        GraphDocument external = m_source.Read(entry.assetPath).document;
        external.AddNode(new GraphNodeRecord(new GraphNodeID("external"), "tests.external"));
        byte[] externalBytes = m_graphCodec.Encode(external, m_serialization);
        File.WriteAllBytes(Path.Combine(m_root, "Assets", "Conflict.ishader"), externalBytes);
        Tick();
        Assert.False(m_runtime.interactions.documents.Save(Assert.Single(m_runtime.interactions.documents.documents).documentID));
        Assert.Equal(externalBytes, File.ReadAllBytes(Path.Combine(m_root, "Assets", "Conflict.ishader")));
        Assert.NotNull(Controller(entry).document.FindNode(pending));
        Assert.True(Assert.Single(m_runtime.interactions.documents.documents).isDirty);
        Assert.True(File.Exists(Path.Combine(m_assets.libraryRoot, "Editor", "ShaderRecovery", AssetID(entry).ToString("N") + ".inno")));
    }

    [Fact]
    public void UndoToPreviousBaselineKeepsExternalSourceConflict()
    {
        AssetFileEntry entry = Create("UndoConflict.ishader");
        SelectAndOpen(entry);
        IEditorInteractionHost interactions = m_runtime.interactions;
        Assert.True(interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument draft = documents!.Open(entry);
        EditorDocumentContext document = Assert.Single(interactions.documents.documents);
        GraphNodeID pending = Controller(entry).AddNode("tests.unsaved", new GraphPosition(40, 50));
        Tick();
        GraphDocument external = m_source.Read(entry.assetPath).document;
        var externalNode = new GraphNodeID("external");
        external.AddNode(new GraphNodeRecord(externalNode, "tests.external"));
        string sourcePath = Path.Combine(m_root, "Assets", entry.assetPath.localPath);
        byte[] externalBytes = m_graphCodec.Encode(external, m_serialization);
        File.WriteAllBytes(sourcePath, externalBytes);
        _ = m_assets.Import(entry.assetPath);
        Tick();
        Assert.Contains("Source changed externally", draft.error);

        Assert.True(interactions.history.Undo().succeeded);
        Tick();
        ShaderGraphSnapshot snapshot = documents.Read(draft);
        Assert.Null(snapshot.document.FindNode(pending));
        Assert.Null(snapshot.document.FindNode(externalNode));
        Assert.False(interactions.documents.Save(document.documentID));
        Assert.True(snapshot.isDirty);
        Assert.True(document.isDirty);
        Assert.Equal(externalBytes, File.ReadAllBytes(sourcePath));
        string recovery = Path.Combine(m_assets.libraryRoot, "Editor", "ShaderRecovery", $"{draft.id:N}.inno");
        Assert.True(File.Exists(recovery));

        Assert.True(interactions.documents.Revert(document.documentID));
        Assert.NotNull(documents.Read(draft).document.FindNode(externalNode));
        Assert.False(document.isDirty);
        Assert.False(File.Exists(recovery));
    }

    [Fact]
    public void SavingAppliesTheGraphWithoutDependingOnFileWatcherAndUndoStaysDraftOnly()
    {
        AssetFileEntry entry = Create("Apply.ishader");
        SelectAndOpen(entry);
        ShaderAsset asset = m_assets.Load<ShaderAsset>(AssetID(entry));
        long before = asset.contentVersion;
        GraphDocumentController controller = Controller(entry);
        GraphDocument graph = controller.document.Clone();
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(
            graph,
            m_serialization,
            m_assetSerializationContext.Create(m_assets)
        );
        definition.name = "Saved Change";
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(
                m_serialization.Serialize(definition, m_assetSerializationContext.Create(m_assets)),
                m_serialization,
                m_assetSerializationContext.Create(m_assets)
            )
        );
        controller.ReplaceDocument(graph, "Rename Shader");
        Tick();
        Assert.Equal(before, asset.contentVersion);
        EditorActionRequest save = m_runtime.interactions.CreateRequest(
            EditorDocumentActionIDs.SAVE,
            Assert.Single(m_runtime.interactions.documents.documents).documentID
        );
        Assert.True(m_runtime.interactions.Execute(save).succeeded);
        Tick();
        Assert.True(m_assets.TryLoad(AssetID(entry), out ShaderAsset? saved));
        Assert.Equal("Saved Change", saved!.definition!.name);
        Assert.True(saved.contentVersion > before);
        long savedVersion = saved.contentVersion;
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Tick();
        Assert.Equal("Saved Change", saved.definition!.name);
        Assert.Equal(savedVersion, saved.contentVersion);
        Assert.True(m_runtime.interactions.Execute(save).accepted);
        Tick();
        Assert.True(m_assets.TryLoad(AssetID(entry), out ShaderAsset? undone));
        Assert.NotEqual("Saved Change", undone!.definition!.name);
    }

    [Fact]
    public void CancelKeepsDraftAndDiscardRestoresDiskWithoutApplyingIt()
    {
        AssetFileEntry entry = Create("Close.ishader");
        SelectAndOpen(entry);
        GraphNodeID node = Controller(entry).AddNode("tests.unsaved", new GraphPosition(0, 0));
        Tick();
        EditorDocumentContext document = Assert.Single(m_runtime.interactions.documents.documents);
        Assert.False(m_runtime.interactions.documents.Close(document.documentID, EditorDocumentCloseMode.Cancel));
        Assert.NotNull(Controller(entry).document.FindNode(node));
        Assert.True(m_runtime.interactions.documents.Close(document.documentID, EditorDocumentCloseMode.Discard));
        SelectAndOpen(entry);
        Assert.Null(Controller(entry).document.FindNode(node));
        Assert.Null(m_source.Read(entry.assetPath).document.FindNode(node));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestartRecoversOnlyTheLatestDraftAndNeverAppliesIt(bool undo)
    {
        AssetFileEntry entry = Create("Recovery.ishader");
        SelectAndOpen(entry);
        byte[] saved = File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath));
        GraphNodeID node = Controller(entry).AddNode("tests.unsaved", new GraphPosition(0, 0));
        Tick();
        if (undo)
        {
            Assert.True(m_runtime.interactions.history.Undo().succeeded);
        }
        // Shutdown must capture even the final undo that has not had an update frame yet.
        m_runtime.Dispose();
        Assert.Equal(saved, File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath)));
        m_runtime = CreateRuntime();
        SelectAndOpen(entry);
        Assert.Equal(!undo, Controller(entry).document.FindNode(node)is not null);
        Assert.Equal(saved, File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath)));
    }

    [Fact]
    public void DraftCompilationNeverReplacesTheCanonicalArtifactAndLayoutChangesDoNotRecompile()
    {
        AssetFileEntry entry = Create("Preview.ishader");
        ShaderAsset shader = m_assets.Load<ShaderAsset>(entry.assetPath);
        byte[] disk = File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath));
        RenderTextureFormat[] formats = Enum.GetValues<RenderTextureFormat>();
        var capabilities = new GraphicsCapabilities(
            GraphicsApi.metal,
            GraphicsCapability.None,
            new GraphicsLimits(256, 8, 8192, 16),
            formats,
            formats,
            formats,
            formats,
            false,
            false
        );
        var compilation = new EditorShaderCompilation(m_artifacts, capabilities);
        RenderShaderArtifact? canonical = null;
        for (int i = 0; i < 100 && canonical is null; i++)
        {
            _ = m_artifacts.GetShaderArtifact(shader, RenderShaderVariant.empty, capabilities, out canonical);
            Thread.Sleep(1);
        }

        Assert.NotNull(canonical);
        GraphDocument draft = m_source.Read(entry.assetPath).document;
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(draft, m_serialization, context);
        ShaderPropertyDefinition property = definition.properties[0];
        property.defaultValue = MaterialValue.FromColor(new EngineColor(0.23f, 1, 1, 1));
        definition.properties[0] = property;
        draft.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
        Guid previewID = Guid.NewGuid();
        EditorShaderDraftCompilationSnapshot Poll(ulong revision)
        {
            EditorShaderDraftCompilationSnapshot result = compilation.RequestDraft(previewID, draft, revision, RenderShaderVariant.empty);
            for (int i = 0; i < 100 && result.state == EditorShaderCompilationState.Compiling; i++)
            {
                Thread.Sleep(1);
                result = compilation.RequestDraft(previewID, draft, revision, RenderShaderVariant.empty);
            }

            return result;
        }

        EditorShaderDraftCompilationSnapshot preview = Poll(1);
        Assert.Equal(EditorShaderCompilationState.Succeeded, preview.state);
        Assert.NotNull(preview.artifact);
        Assert.NotEqual(canonical!.contentHash, preview.artifact!.contentHash);
        draft.nodes[0].position = new(123, 456);
        Assert.Same(preview.artifact, Poll(2).artifact);
        GraphNodeRecord output = draft.nodes.First(value => value.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID);
        draft.RemoveNode(output.id);
        EditorShaderDraftCompilationSnapshot failed = Poll(3);
        Assert.Equal(EditorShaderCompilationState.Failed, failed.state);
        Assert.True(failed.usingLastGood);
        Assert.Same(preview.artifact, failed.artifact);
        _ = m_artifacts.GetShaderArtifact(shader, RenderShaderVariant.empty, capabilities, out RenderShaderArtifact? unchanged);
        Assert.Same(canonical, unchanged);
        Assert.Equal(disk, File.ReadAllBytes(Path.Combine(m_root, "Assets", entry.assetPath.localPath)));
        compilation.ReleaseDraft(previewID);
    }

    private GraphPosition ReadPosition(
        AssetFileEntry entry,
        GraphNodeID id
    ) => m_source.Read(entry.assetPath).document.FindNode(id)!.position;
}
