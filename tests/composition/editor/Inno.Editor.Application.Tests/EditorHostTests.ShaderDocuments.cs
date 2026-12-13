using System;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Application;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;
using Inno.Runtime;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    private readonly GraphDocumentCodec m_graphCodec = new();

    [Fact]
    public void ImportSettingActionsPersistFailureStatesAndCancelWithoutPresentation()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out AssetImportSettingsEdits? edits));
        var path = new AssetPath(new AssetSourceID(), "Function.ishadersource");
        File.WriteAllText(Path.Combine(m_project, "Assets", path.localPath), "float Evaluate(float input) { return input; }");
        host.project.assets.Rescan();
        Assert.False(host.project.assets.Import(path));
        Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        var target = new EditorObjectReference(entry);
        AssetImportSettingsSnapshot before = host.project.assets.GetImportSettings(path);
        ShaderSourceImportSettings settings = Assert.IsType<ShaderSourceImportSettings>(before.value);
        settings.catalogPath = "Functions/Shared";
        AssetImportSettingsRequest argument = edits!.CaptureRequest(settings, before.fingerprint);
        EditorActionRequest request = host.interactions.CreateRequest(AssetActionIDs.IMPORT_SETTINGS, argument, [target]);
        settings.catalogPath = "Caller mutation";
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal("false", result.values["imported"]);
        Assert.Equal("Functions/Shared", Current().catalogPath);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(string.Empty, Current().catalogPath);
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.Equal("Functions/Shared", Current().catalogPath);
        int undoCount = host.interactions.GetHistory().undoCount;
        using (EditorActionClient client = host.interactions.CreateClient())
        {
            Guid operation = client.BeginEdit("Import settings").operationID;
            AssetImportSettingsSnapshot current = host.project.assets.GetImportSettings(path);
            settings = Assert.IsType<ShaderSourceImportSettings>(current.value);
            settings.catalogPath = "Temporary";
            EditorActionResult updated = client.Update(
                operation,
                host.interactions.CreateRequest(
                    AssetActionIDs.IMPORT_SETTINGS,
                    edits.CaptureRequest(settings, current.fingerprint),
                    [target]
                )
            );
            Assert.True(updated.succeeded, updated.message);
            Assert.Equal("Temporary", Current().catalogPath);
            Assert.True(client.Cancel(operation).succeeded);
        }
        Assert.Equal("Functions/Shared", Current().catalogPath);
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);

        ShaderSourceImportSettings Current()
            => Assert.IsType<ShaderSourceImportSettings>(host.project.assets.GetImportSettings(path).value);
    }

    [Fact]
    public void ShaderSubgraphRerouteAndSourceCopyShareReversibleFeatureOwnership()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        EditorActionResult created = host.interactions.Execute(
            host.interactions.CreateRequest(
                ShaderActionIDs.CREATE_ASSET,
                new AssetCreationRequest { template = "inno.shader.raster" }
            )
        );
        EditorObjectReference target = Assert.Single(created.objects);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/open", [target])).succeeded);
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out AssetFileEntry entry)
        );
        ShaderDocument source = documents!.Open(entry);
        string stage = documents.Read(source).document.nodes.First(
            static node => node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID
        ).id.value;
        foreach (string nodeID in new[] { "first", "second" })
        {
            var node = new ShaderNodeCreation
            {
                documentID = source.documentID,
                revision = documents.Read(source).token,
                nodeID = nodeID,
                definitionID = nodeID == "first" ? "inno.shader.constant" : "inno.shader.reroute",
                stageID = stage,
                outputNodeID = nodeID == "first" ? string.Empty : "first",
                outputPortID = nodeID == "first" ? string.Empty : "value"
            };
            EditorActionResult result = Run(ShaderActionIDs.CREATE_NODE, node);
            Assert.True(result.succeeded, result.message);
        }
        GraphEdgeRecord original = documents.Read(source).document.edges.Single(edge => edge.input.nodeID.value == "second");
        ShaderGraphSelection edgeSelection = Selection();
        edgeSelection.edgeID = original.id.value;
        var reroute = new ShaderRerouteCreation
        {
            documentID = edgeSelection.documentID,
            revision = edgeSelection.revision,
            edgeID = edgeSelection.edgeID,
            nodeID = "inserted",
            x = 40,
            y = 70
        };
        EditorActionResult inserted = Run(ShaderActionIDs.REROUTE, reroute);
        Assert.True(inserted.succeeded, inserted.message);
        Assert.Equal("inserted", inserted.values["nodeID"]);
        Assert.Equal(new GraphPosition(40, 70), documents.Read(source).document.FindNode(new GraphNodeID("inserted"))!.position);
        Assert.DoesNotContain(documents.Read(source).document.edges, edge => edge.id == original.id);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Contains(documents.Read(source).document.edges, edge => edge.id == original.id);
        Assert.Equal(EditorActionStatus.Conflict, Run(ShaderActionIDs.REROUTE, reroute).status);
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("inserted")));

        int undoCount = host.interactions.GetHistory().undoCount;
        using (EditorActionClient client = host.interactions.CreateClient())
        {
            Guid operation = client.BeginEdit("Extract reusable Shader").operationID;
            EditorActionResult temporary = client.Update(
                operation,
                host.interactions.CreateRequest(ShaderActionIDs.COLLAPSE_SUBGRAPH, Selection("inserted"), [target])
            );
            Assert.True(temporary.succeeded, temporary.message);
            Guid temporaryID = Guid.Parse(temporary.values["sourceAssetID"]);
            Assert.True(host.project.assets.TryGetInfo(temporaryID, out AssetInfo? temporaryInfo));
            AssetPath temporaryPath = temporaryInfo!.assetPath;
            Assert.True(client.Cancel(operation).succeeded);
            Assert.False(host.project.assets.TryGetFileSystemEntry(temporaryPath, out _));
            Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("inserted")));
            Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        }
        EditorActionResult collapsed = Run(ShaderActionIDs.COLLAPSE_SUBGRAPH, Selection("inserted"));
        Assert.True(collapsed.succeeded, collapsed.message);
        Assert.Equal(undoCount + 1, host.interactions.GetHistory().undoCount);
        string callID = collapsed.values["nodeID"];
        Guid childID = Guid.Parse(collapsed.values["sourceAssetID"]);
        Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("inserted")));
        Assert.Equal(
            ShaderGraphNodes.CALL_DEFINITION_ID,
            documents.Read(source).document.FindNode(new GraphNodeID(callID))!.definitionID
        );
        Assert.True(host.project.assets.TryGetInfo(childID, out AssetInfo? childInfo));
        AssetPath childPath = childInfo!.assetPath;
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("inserted")));
        Assert.False(host.project.assets.TryGetFileSystemEntry(childPath, out _));
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID(callID)));
        Assert.True(host.project.assets.TryGetInfo(childID, out _));

        EditorActionResult copied = Run(ShaderActionIDs.COPY_TO_PROJECT, Selection());
        Assert.True(copied.succeeded, copied.message);
        EditorObjectReference copy = Assert.Single(copied.objects);
        var copyPath = new AssetPath(new AssetSourceID(), "New Shader Copy.ishader");
        Assert.True(host.project.assets.TryGetFileSystemEntry(copyPath, out AssetFileEntry copyEntry));
        Assert.Equal(copy.persistentID, copyEntry.identity.persistentID);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.False(host.project.assets.TryGetFileSystemEntry(copyPath, out _));
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.True(host.project.assets.TryGetFileSystemEntry(copyPath, out copyEntry));
        Assert.Equal(copy.persistentID, copyEntry.identity.persistentID);

        ShaderGraphSelection Selection(params string[] nodes)
            => new()
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            nodeIDs = nodes,
            stageID = stage
        };

        EditorActionResult Run(
            string action,
            object argument
        ) => host.interactions.Execute(host.interactions.CreateRequest(action, argument, [target]));
    }

    [Fact]
    public void ShaderSelectionCommandsCopyGroupAndReplayWithoutCanvasOwnership()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        EditorActionResult created = host.interactions.Execute(
            host.interactions.CreateRequest(
                ShaderActionIDs.CREATE_ASSET,
                new AssetCreationRequest { template = "inno.shader.raster" }
            )
        );
        EditorObjectReference target = Assert.Single(created.objects);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/open", [target])).succeeded);
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out AssetFileEntry entry)
        );
        ShaderDocument source = documents!.Open(entry);
        foreach (string nodeID in new[] { "first", "second" })
        {
            var node = new ShaderNodeCreation
            {
                documentID = source.documentID,
                revision = documents.Read(source).token,
                nodeID = nodeID,
                definitionID = nodeID == "first" ? "inno.shader.constant" : "inno.shader.reroute",
                outputNodeID = nodeID == "first" ? string.Empty : "first",
                outputPortID = nodeID == "first" ? string.Empty : "value"
            };
            EditorActionResult result = host.interactions.Execute(
                host.interactions.CreateRequest(ShaderActionIDs.CREATE_NODE, node, [target])
            );
            Assert.True(result.succeeded, result.message);
        }
        EditorActionResult grouped = Run(ShaderActionIDs.GROUP, "first", "second");
        Assert.True(grouped.succeeded, grouped.message);
        string groupID = grouped.values["groupID"];
        ShaderGraphGroup[] groups = documents.ReadGroups(documents.Read(source).document);
        Assert.Equal(groupID, Assert.Single(groups).id);
        groups[0].nodes[0] = "detached";
        Assert.Contains("first", documents.ReadGroups(documents.Read(source).document)[0].nodes);
        int undoCount = host.interactions.GetHistory().undoCount;
        EditorActionResult copied = Run(ShaderActionIDs.COPY, "first", "second");
        Assert.True(copied.succeeded, copied.message);
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        using (EditorActionClient client = host.interactions.CreateClient())
        {
            Guid operation = client.BeginEdit("Cut Shader selection").operationID;
            EditorActionResult cut = client.Update(
                operation,
                host.interactions.CreateRequest(ShaderActionIDs.CUT, Selection("first", "second"), [target])
            );
            Assert.True(cut.succeeded, cut.message);
            Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("first")));
            Assert.Empty(documents.ReadGroups(documents.Read(source).document));
            Assert.True(client.Cancel(operation).succeeded);
        }
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("first")));
        Assert.Equal(groupID, Assert.Single(documents.ReadGroups(documents.Read(source).document)).id);
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        var paste = new ShaderGraphPaste
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            data = Convert.FromBase64String(copied.values["clipboard"]),
            sourceAssetID = Guid.Parse(copied.values["sourceAssetID"])
        };
        paste.stageID = "first";
        Assert.False(host.interactions.Query(host.interactions.CreateRequest(ShaderActionIDs.PASTE, paste, [target])).canExecute);
        paste.stageID = string.Empty;
        EditorActionResult pasted = host.interactions.Execute(host.interactions.CreateRequest(ShaderActionIDs.PASTE, paste, [target]));
        Assert.True(pasted.succeeded, pasted.message);
        string[] inserted = pasted.values.Values.ToArray();
        Assert.Equal(2, inserted.Length);
        Assert.All(inserted, id => Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID(id))));
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.All(inserted, id => Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID(id))));
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.All(inserted, id => Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID(id))));
        Assert.True(Run(ShaderActionIDs.DISCONNECT, "first").succeeded);
        Assert.DoesNotContain(documents.Read(source).document.edges, edge => edge.output.nodeID.value == "first");
        ShaderGraphSelection selected = Selection();
        selected.groupID = groupID;
        Assert.True(host.interactions.Execute(host.interactions.CreateRequest(ShaderActionIDs.UNGROUP, selected, [target])).succeeded);
        Assert.Empty(documents.ReadGroups(documents.Read(source).document));
        Assert.True(Run(ShaderActionIDs.FORMAT).succeeded);
        Assert.True(Run(ShaderActionIDs.DELETE, "first", "second").succeeded);
        Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("first")));
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("first")));

        ShaderGraphSelection Selection(params string[] nodes)
            => new()
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            nodeIDs = nodes
        };

        EditorActionResult Run(
            string action,
            params string[] nodes
        ) => host.interactions.Execute(host.interactions.CreateRequest(action, Selection(nodes), [target]));
    }

    [Fact]
    public void ExplicitShaderOutputCreationPreservesRevisionAndRejectsDuplicateStages()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        EditorActionResult created = host.interactions.Execute(
            host.interactions.CreateRequest(
                ShaderActionIDs.CREATE_ASSET,
                new AssetCreationRequest { template = "inno.shader.raster" }
            )
        );
        EditorObjectReference target = Assert.Single(created.objects);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/open", [target])).succeeded);
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out AssetFileEntry entry)
        );
        ShaderDocument source = documents!.Open(entry);
        var output = new ShaderOutputCreation
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            nodeID = "compute-output",
            stage = ShaderStage.Compute,
            x = 100,
            y = 50
        };
        EditorActionRequest request = host.interactions.CreateRequest(ShaderActionIDs.CREATE_OUTPUT, output, [target]);
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal("compute-output", result.values["stageID"]);
        Assert.Equal(new GraphPosition(100, 50), documents.Read(source).document.FindNode(new GraphNodeID("compute-output"))!.position);
        output.nodeID = "duplicate-output";
        output.revision = documents.Read(source).token;
        EditorActionRequest duplicate = host.interactions.CreateRequest(ShaderActionIDs.CREATE_OUTPUT, output, [target]);
        Assert.False(host.interactions.Query(duplicate).canExecute);
        Assert.False(host.interactions.Execute(duplicate).succeeded);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("compute-output")));
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(new GraphNodeID("compute-output")));
    }

    [Fact]
    public void ShaderNodeRequestsAreExplicitCopiedAndReversibleWithoutCanvasState()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        EditorActionResult created = host.interactions.Execute(
            host.interactions.CreateRequest(
                ShaderActionIDs.CREATE_ASSET,
                new AssetCreationRequest { template = "inno.shader.raster" }
            )
        );
        Assert.True(created.succeeded, created.message);
        EditorObjectReference target = Assert.Single(created.objects);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/open", [target])).succeeded);
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out AssetFileEntry entry)
        );
        ShaderDocument source = documents!.Open(entry);
        ShaderGraphSnapshot before = documents.Read(source);
        var argument = new ShaderNodeCreation
        {
            documentID = source.documentID,
            revision = before.token,
            nodeID = "explicit-constant",
            definitionID = "inno.shader.constant",
            x = 45,
            y = 62
        };
        EditorActionRequest request = host.interactions.CreateRequest(ShaderActionIDs.CREATE_NODE, argument, [target]);
        argument.x = 900;
        int count = before.document.nodes.Count;
        Assert.True(host.interactions.Query(request).canExecute);
        Assert.Equal(count, documents.Read(source).document.nodes.Count);
        EditorActionResult added = host.interactions.Execute(request);
        Assert.True(added.succeeded, added.message);
        Assert.Equal("explicit-constant", added.values["nodeID"]);
        Assert.Equal(target, Assert.Single(added.objects));
        Assert.Equal(new GraphPosition(45, 62), documents.Read(source).document.FindNode(new GraphNodeID("explicit-constant"))!.position);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("explicit-constant")));
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Redo().succeeded);
        argument.nodeID = "connected-reroute";
        argument.definitionID = "inno.shader.reroute";
        argument.outputNodeID = "explicit-constant";
        argument.outputPortID = "value";
        argument.revision = documents.Read(source).token;
        EditorActionRequest connection = host.interactions.CreateRequest(ShaderActionIDs.CREATE_NODE, argument, [target]);
        using EditorActionClient client = host.interactions.CreateClient();
        EditorActionResult edit = client.BeginEdit("Create connected node");
        Assert.True(client.Update(edit.operationID, connection).succeeded);
        GraphDocument graph = documents.Read(source).document;
        Assert.Contains(
            graph.edges,
            edge => edge.input.nodeID.value == "connected-reroute" && edge.output.nodeID.value == "explicit-constant"
        );
        Assert.True(client.Cancel(edit.operationID).succeeded);
        Assert.Null(documents.Read(source).document.FindNode(new GraphNodeID("connected-reroute")));
        Assert.Equal("explicit-constant", added.values["nodeID"]);
    }

    [Fact]
    public void ShaderLifecycleActionsRunWithoutCanvasAndKeepCreationReversible()
    {
        EngineHost? engine = null;
        using InteractionFixture host = OpenInteractions(CreateOptions(value => engine = value));
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        var creation = new AssetCreationRequest
        {
            directory = new AssetPath(new AssetSourceID(), string.Empty).ToString(),
            template = "inno.shader.raster"
        };
        EditorActionRequest request = host.interactions.CreateRequest(ShaderActionIDs.CREATE_ASSET, creation);
        Assert.True(host.interactions.Query(request).canExecute);
        Assert.Empty(host.interactions.GetDocuments());
        EditorActionResult created = host.interactions.Execute(request);
        Assert.True(created.succeeded, created.message);
        EditorObjectReference identity = Assert.Single(created.objects);
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out AssetFileEntry entry)
        );
        Assert.Equal(identity.persistentID, entry.identity.persistentID);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.False(File.Exists(Path.Combine(m_project, "Assets", "New Shader.ishader")));
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.True(host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Shader.ishader"), out entry));
        Assert.Equal(identity.persistentID, entry.identity.persistentID);
        identity = new EditorObjectReference(entry);
        EditorActionResult opened = host.interactions.Execute(new EditorActionRequest("editor/open", [identity]));
        Assert.True(opened.succeeded, opened.message);
        Assert.Equal(identity, Assert.Single(opened.objects));
        Assert.True(documents!.TryGet(entry, out ShaderDocument source));
        ShaderGraphSnapshot snapshot = documents.Read(source);
        GraphDocument candidate = snapshot.document.Clone();
        var node = new GraphNodeRecord(new GraphNodeID("fixture-value"), "inno.shader.constant");
        candidate.AddNode(node);
        ApplyShaderEdit(host, documents, source, snapshot, candidate, "Add Shader node");
        var reload = new EditorActionRequest(ShaderActionIDs.RELOAD, [identity]);
        Assert.True(host.interactions.Execute(reload).succeeded);
        Assert.Null(documents.Read(source).document.FindNode(node.id));
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.NotNull(documents.Read(source).document.FindNode(node.id));
        var save = new EditorActionRequest(ShaderActionIDs.SAVE, [identity]);
        Assert.True(host.interactions.Execute(save).succeeded);
        GraphDocument saved = m_graphCodec.Decode(
            File.ReadAllBytes(Path.Combine(m_project, "Assets", "New Shader.ishader")),
            engine!.serialization
        );
        Assert.NotNull(saved.FindNode(node.id));
        Assert.True(host.interactions.documents.Close(source.documentID, EditorDocumentCloseMode.Discard));
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShaderDocumentsSaveInspectAndReopenWithoutCreatingPresentation(bool saveThroughWorkbench)
    {
        EngineHost? engine = null;
        using InteractionFixture host = OpenInteractions(CreateOptions(value => engine = value));
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        var path = new AssetPath(new AssetSourceID(), "Fixture.ishader");
        var graph = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("value"), "inno.shader.constant");
        graph.AddNode(node);
        File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), m_graphCodec.Encode(graph, engine!.serialization));
        host.project.assets.Rescan();
        _ = host.project.assets.Import(path);
        Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        ShaderDocument source = documents!.Open(entry);
        ShaderGraphSnapshot controller = documents.Read(source);
        ShaderGraphInspection inspection = documents.Inspect(source);
        Assert.Equal("value", Assert.Single(inspection.ports[node.id]).id);
        Assert.Empty(inspection.nodeErrors);
        Assert.False(controller.isDirty);
        GraphDocument changed = controller.document.Clone();
        changed.FindNode(node.id)!.position = new(140, 90);
        ApplyShaderEdit(host, documents, source, controller, changed, "Move source node");
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(new GraphPosition(), documents.Read(source).document.FindNode(node.id)!.position);
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? scenes));
        Assert.Empty(scenes!.GetScenes());
        EditorActionRequest save = saveThroughWorkbench
                                   ? new EditorActionRequest(SceneActionIDs.SAVE)
                                   : host.interactions.CreateRequest(EditorDocumentActionIDs.SAVE, source.documentID);
        Assert.True(host.interactions.Execute(save).succeeded);
        Assert.False(documents.Read(source).isDirty);
        GraphDocument saved = m_graphCodec.Decode(
            File.ReadAllBytes(Path.Combine(m_project, "Assets", path.localPath)),
            engine.serialization
        );
        Assert.Equal(new GraphPosition(140, 90), saved.FindNode(node.id)!.position);
        Assert.True(saved.FindNode(node.id)!.values.ContainsKey("inno.editor.ports"));
        Assert.True(host.interactions.documents.Close(source.documentID, EditorDocumentCloseMode.Discard));
        Assert.Throws<InvalidOperationException>(() => documents.Read(source));
        ShaderDocument reopened = documents.Open(entry);
        Assert.NotEqual(source.documentID, reopened.documentID);
        Assert.Equal(new GraphPosition(140, 90), documents.Read(reopened).document.FindNode(node.id)!.position);
        Assert.Equal("float", Assert.Single(inspection.ports[node.id]).type.id);
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ShaderRecoverySurvivesHostShutdownWithoutSavingTheSource()
    {
        var path = new AssetPath(new AssetSourceID(), "Recovery.ishader");
        var nodeID = new GraphNodeID("recoverable");
        ShaderDocument retired;
        ShaderDocuments oldOwner;
        byte[] disk;
        EngineHost? engine = null;
        using (InteractionFixture host = OpenInteractions(CreateOptions(value => engine = value)))
        {
            Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
            oldOwner = documents!;
            var graph = new GraphDocument();
            graph.AddNode(new GraphNodeRecord(nodeID, "inno.shader.constant"));
            disk = m_graphCodec.Encode(graph, engine!.serialization);
            File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), disk);
            host.project.assets.Rescan();
            _ = host.project.assets.Import(path);
            Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
            retired = documents!.Open(entry);
            ShaderGraphSnapshot controller = documents.Read(retired);
            GraphDocument changed = controller.document.Clone();
            changed.FindNode(nodeID)!.position = new(45, 67);
            ApplyShaderEdit(host, documents, retired, controller, changed, "Unsaved Shader edit");
        }
        Assert.Throws<InvalidOperationException>(() => oldOwner.Read(retired));
        Assert.Equal(disk, File.ReadAllBytes(Path.Combine(m_project, "Assets", path.localPath)));
        using InteractionFixture restored = OpenInteractions(CreateOptions());
        Assert.True(restored.interactions.TryGetModule(out ShaderDocuments? owner));
        Assert.True(restored.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry restoredEntry));
        ShaderDocument recovered = owner!.Open(restoredEntry);
        Assert.Equal(new GraphPosition(45, 67), owner.Read(recovered).document.FindNode(nodeID)!.position);
        Assert.True(owner.Read(recovered).isDirty);
        Assert.Throws<InvalidOperationException>(() => owner.Read(retired));
    }

    [Fact]
    public void TypedShaderNodeValuesRoundTripThroughSharedHistory()
    {
        EngineHost? engine = null;
        using InteractionFixture host = OpenInteractions(CreateOptions(value => engine = value));
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        var path = new AssetPath(new AssetSourceID(), "Constant.ishader");
        var graph = new GraphDocument();
        var id = new GraphNodeID("constant");
        graph.AddNode(new GraphNodeRecord(id, "inno.shader.constant"));
        File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), m_graphCodec.Encode(graph, engine!.serialization));
        host.project.assets.Rescan();
        Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        ShaderDocument source = documents!.Open(entry);
        ShaderGraphSnapshot snapshot = documents.Read(source);
        GraphNodeRecord node = Assert.IsType<GraphNodeRecord>(snapshot.document.FindNode(id));
        documents.WriteNodeValue(node, "type", "uint");
        documents.WriteNodeValue(node, "value", uint.MaxValue);
        Assert.Equal("float", documents.Inspect(source).ports[id].Single().type.id);

        ApplyShaderEdit(host, documents, source, snapshot, snapshot.document, "Change Constant");
        Assert.Equal("uint", documents.Inspect(source).ports[id].Single().type.id);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal("float", documents.Inspect(source).ports[id].Single().type.id);
        Assert.True(host.interactions.history.Redo().succeeded);
        GraphNodeRecord restored = Assert.IsType<GraphNodeRecord>(documents.Read(source).document.FindNode(id));
        Assert.Equal(uint.MaxValue, documents.ReadNodeValue(restored, "value", 0u));
    }

    [Fact]
    public void ShaderAssignmentsCopyDataRejectStaleRevisionsAndCancelAsOneClientEdit()
    {
        EngineHost? engine = null;
        using InteractionFixture host = OpenInteractions(CreateOptions(value => engine = value));
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        var path = new AssetPath(new AssetSourceID(), "Versioned.ishader");
        var graph = new GraphDocument();
        var nodeID = new GraphNodeID("value");
        graph.AddNode(new GraphNodeRecord(nodeID, "inno.shader.constant"));
        File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), m_graphCodec.Encode(graph, engine!.serialization));
        host.project.assets.Rescan();
        Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        ShaderDocument source = documents!.Open(entry);
        ShaderGraphSnapshot initial = documents.Read(source);
        initial.document.FindNode(nodeID)!.position = new(15, 20);
        Assert.Equal(new GraphPosition(), documents.Read(source).document.FindNode(nodeID)!.position);
        AssetDraftAssignment assignment = documents.CaptureAssignment(source, initial.document, initial.token);
        var edit = new ShaderGraphEdit { assignment = assignment, name = "Move Shader value" };
        EditorActionRequest request = host.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit);
        Array.Clear(assignment.data);
        Assert.True(host.interactions.Execute(request).succeeded);
        Assert.Equal(new GraphPosition(15, 20), documents.Read(source).document.FindNode(nodeID)!.position);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.Equal(new GraphPosition(), documents.Read(source).document.FindNode(nodeID)!.position);
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Uncommitted Shader changes").operationID;
        ShaderGraphSnapshot before = documents.Read(source);
        before.document.FindNode(nodeID)!.position = new(40, 50);
        var pending = new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(source, before.document, before.token),
            name = "Move source"
        };
        EditorActionRequest pendingRequest = host.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, pending);
        Assert.True(client.Update(operation, pendingRequest).succeeded);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(pendingRequest).status);
        Assert.True(client.Cancel(operation).succeeded);
        Assert.Equal(new GraphPosition(), documents.Read(source).document.FindNode(nodeID)!.position);
        Assert.Equal(0, host.interactions.GetHistory().transactionDepth);
        var corrupt = new ShaderGraphEdit
        {
            assignment = new AssetDraftAssignment
            {
                assetID = source.id,
                documentID = source.documentID,
                revision = documents.Read(source).token,
                data = [1, 2, 3]
            },
            name = "Invalid graph"
        };
        EditorActionRequest invalid = host.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, corrupt);
        Assert.False(host.interactions.Execute(invalid).succeeded);
        Assert.Equal(new GraphPosition(), documents.Read(source).document.FindNode(nodeID)!.position);
    }

    private static void ApplyShaderEdit(
        InteractionFixture host,
        ShaderDocuments documents,
        ShaderDocument source,
        ShaderGraphSnapshot snapshot,
        GraphDocument graph,
        string name
    ) {
        var edit = new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(source, graph, snapshot.token),
            name = name
        };
        EditorActionResult result = host.interactions.Execute(host.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit));
        Assert.True(result.succeeded, result.message);
    }
}
