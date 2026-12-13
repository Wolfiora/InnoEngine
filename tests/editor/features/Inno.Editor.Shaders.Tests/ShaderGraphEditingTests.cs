using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

using EngineColor = Inno.Core.Mathematics.Color;
using EngineVector4 = Inno.Core.Mathematics.Vector4;

namespace Inno.Editor.Shaders.Tests;

public sealed class ShaderGraphEditingTests : ShaderEditorFixture
{
    private readonly ShaderParameterMetadata m_shaderParameterMetadata = new();
    private readonly EditorTextDocuments m_editorTextDocuments = new();
    private readonly EditorTextLanguages m_editorTextLanguages = new();
    private readonly EditorTextStyles m_editorTextStyles = new();

    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphPrograms m_shaderGraphPrograms = new();
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();
    private readonly ShaderGraphBindings m_shaderGraphBindings = new();
    private readonly ShaderSourceBundle m_shaderSourceBundle = new();
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly SerializationContext m_emptyContext = new();

    [Fact]
    public void ReturningToSavedGraphClearsDocumentDirtyStateAndRecovery()
    {
        AssetFileEntry entry = Create("SavedBaseline.ishader");
        SelectAndOpen(entry);
        IEditorInteractionHost interactions = m_runtime.interactions;
        Assert.True(interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument source = documents!.Open(entry);
        var nodeID = new GraphNodeID("position");
        var savedPosition = new GraphPosition(111f, 222f);
        var editedPosition = new GraphPosition(333f, 444f);
        string recoveryPath = Path.Combine(m_assets.libraryRoot, "Editor", "ShaderRecovery", $"{source.id:N}.inno");

        Move(savedPosition);
        Assert.True(interactions.documents.Save(source.documentID));
        Tick();
        Move(editedPosition);
        AssertDraft(editedPosition, dirty: true);

        Assert.True(interactions.history.Undo().succeeded);
        Tick();
        AssertDraft(savedPosition, dirty: false);
        Assert.Equal(savedPosition, m_source.Read(entry.assetPath).document.FindNode(nodeID)!.position);

        Assert.True(interactions.history.Redo().succeeded);
        Tick();
        AssertDraft(editedPosition, dirty: true);

        Move(savedPosition);
        AssertDraft(savedPosition, dirty: false);

        void Move(GraphPosition position)
        {
            ShaderGraphSnapshot snapshot = documents.Read(source);
            snapshot.document.FindNode(nodeID)!.position = position;
            var edit = new ShaderGraphEdit
            {
                assignment = documents.CaptureAssignment(source, snapshot.document, snapshot.token),
                name = "Move Shader Node"
            };
            Assert.True(interactions.Execute(interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit)).succeeded);
        }

        void AssertDraft(
            GraphPosition position,
            bool dirty
        ) {
            ShaderGraphSnapshot snapshot = documents.Read(source);
            EditorDocumentContext document = Assert.Single(interactions.documents.documents, item => item.documentID == source.documentID);
            Assert.Equal(position, snapshot.document.FindNode(nodeID)!.position);
            Assert.Equal(dirty, snapshot.isDirty);
            Assert.Equal(dirty, document.isDirty);
            Assert.Equal(dirty, File.Exists(recoveryPath));
        }
    }

    [Fact]
    public void ColorDefaultEditUsesDraftHistoryAndPersistsOnReopen()
    {
        AssetFileEntry entry = Create("ColorDefault.ishader");
        SelectAndOpen(entry);
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument source = documents!.Open(entry);
        ShaderGraphSnapshot snapshot = documents.Read(source);
        var colorNode = new GraphNodeID("color");
        var positionNode = new GraphNodeID("position");
        var white = new EngineVector4(1f, 1f, 1f, 1f);
        var tint = new EngineVector4(0.25f, 0.5f, 0.75f, 0.5f);
        Assert.Equal(white, documents.ReadColorDefault(snapshot.document, colorNode));
        Assert.Null(documents.ReadColorDefault(snapshot.document, positionNode));

        GraphDocument candidate = snapshot.document.Clone();
        documents.WriteColorDefault(candidate, colorNode, new EngineColor(tint.x, tint.y, tint.z, tint.w));
        var edit = new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(source, candidate, snapshot.token),
            name = "Edit Shader Color Default"
        };
        Assert.True(m_runtime.interactions.Execute(m_runtime.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit)).succeeded);
        Assert.Equal(tint, documents.ReadColorDefault(documents.Read(source).document, colorNode));
        Assert.Equal(white, documents.ReadColorDefault(m_source.Read(entry.assetPath).document, colorNode));

        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(white, documents.ReadColorDefault(documents.Read(source).document, colorNode));
        ShaderGraphSnapshot undone = documents.Read(source);
        GraphDocument unchanged = undone.document.Clone();
        documents.WriteColorDefault(unchanged, colorNode, new EngineColor(white.x, white.y, white.z, white.w));
        var sameColor = new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(source, unchanged, undone.token),
            name = "Edit Shader Color Default"
        };
        Assert.True(m_runtime.interactions.Execute(m_runtime.interactions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, sameColor)).succeeded);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(tint, documents.ReadColorDefault(documents.Read(source).document, colorNode));

        Assert.True(m_runtime.interactions.For("panel/rendering.shader-editor", entry).Execute(ShaderActionIDs.SAVE).succeeded);
        Assert.True(m_runtime.interactions.documents.Close(source.documentID, EditorDocumentCloseMode.Discard));
        SelectAndOpen(entry);
        GraphDocument reopened = documents.Read(documents.Open(entry)).document;
        Assert.Equal(tint, documents.ReadColorDefault(reopened, colorNode));
        Assert.Equal(
            snapshot.document.edges.Select(static edge => (edge.id, edge.output, edge.input)),
            reopened.edges.Select(static edge => (edge.id, edge.output, edge.input))
        );
    }

    [Fact]
    public void InterfaceLabelsFollowDeclarationsWithoutChangingTheGraph()
    {
        AssetFileEntry entry = Create("InterfaceLabels.ishader");
        GraphDocument graph = m_source.Read(entry.assetPath).document;
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));

        var vertex = new GraphNodeID("vertex");
        var fragment = new GraphNodeID("fragment");
        var color = new GraphNodeID("color");
        var position = new GraphNodeID("position");
        var clipPosition = new GraphEndpoint(vertex, new GraphPortID("position"));
        var targetColor = new GraphEndpoint(fragment, new GraphPortID("color"));
        ShaderGraphLabels labels = documents!.ReadLabels(graph);
        Assert.Equal("Vertex Output", labels.titles[vertex]);
        Assert.Equal("Fragment Output", labels.titles[fragment]);
        Assert.Equal("Position", labels.titles[position]);
        Assert.Equal("Color", labels.titles[color]);
        Assert.Equal("Clip Position", labels.ports[clipPosition]);
        Assert.Equal("Color 0", labels.ports[targetColor]);

        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        definition.properties[0].displayName = "Ambient Tint";
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
        GraphNodeRecord fragmentNode = graph.FindNode(fragment)!;
        ShaderGraphStageSettings settings = documents.ReadNodeValue(
            fragmentNode,
            ShaderGraphDocument.SETTINGS_KEY,
            new ShaderGraphStageSettings()
        );
        settings.outputs[0].location = 2;
        documents.WriteNodeValue(fragmentNode, ShaderGraphDocument.SETTINGS_KEY, settings);

        byte[] before = m_graphCodec.Encode(graph, m_serialization);
        labels = documents.ReadLabels(graph);
        Assert.Equal("Ambient Tint", labels.titles[color]);
        Assert.Equal("Color 2", labels.ports[targetColor]);
        Assert.Equal(before, m_graphCodec.Encode(graph, m_serialization));
    }

    [Fact]
    public void PassViewsShareTheSameAuthoredStageAndExcludeOtherStages()
    {
        GraphDocument graph = m_source.Read(Create("PassViews.ishader").assetPath).document;
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        ShaderPassDefinition main = Assert.Single(definition.passes);
        ShaderPassDefinition shared = main.Copy();
        shared.name = "Alternate";
        definition.passes = [main, shared];
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
        var vertex = new GraphNodeID("vertex");
        var fragment = new GraphNodeID("fragment");
        graph = m_shaderGraphPrograms.Bind(graph, shared.name, [vertex], m_serialization, context);
        byte[] before = m_graphCodec.Encode(graph, m_serialization);

        IReadOnlyList<ShaderGraphView> views = documents!.ReadViews(graph);
        ShaderGraphView mainVertex = Assert.Single(views, view => view.pass == main.name && view.stageID == vertex);
        ShaderGraphView alternateVertex = Assert.Single(views, view => view.pass == shared.name && view.stageID == vertex);
        ShaderGraphView alternatePass = Assert.Single(views, view => view.pass == shared.name && view.stageID is null);
        Assert.Equal(ShaderStage.Vertex, mainVertex.stage);
        Assert.Contains(new GraphNodeID("position"), mainVertex.nodes);
        Assert.DoesNotContain(fragment, mainVertex.nodes);
        Assert.True(mainVertex.nodes.SetEquals(alternateVertex.nodes));
        Assert.True(mainVertex.nodes.SetEquals(alternatePass.nodes));
        Assert.Equal(before, m_graphCodec.Encode(graph, m_serialization));
    }

    [Fact]
    public void MalformedDefinitionLeavesStructuralInterfaceLabelsAvailable()
    {
        GraphDocument graph = m_source.Read(Create("DamagedDefinition.ishader").assetPath).document;
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(new byte[] { 1, 2, 3 }, m_serialization, context)
        );

        Assert.Throws<InvalidDataException>(() => m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context));

        ShaderGraphLabels labels = documents!.ReadLabels(graph);
        Assert.Equal("Position", labels.titles[new GraphNodeID("position")]);
        Assert.Equal("Color", labels.titles[new GraphNodeID("color")]);
        Assert.Equal("Fragment Output", labels.titles[new GraphNodeID("fragment")]);
        Assert.Contains(documents.ReadViews(graph), static view => view.pass.Length == 0 && view.stage == ShaderStage.Fragment);
    }

    [Fact]
    public void ParameterPresentationRoundTripsWithoutChangingTheRuntimeDefinitionOrSemanticProgram()
    {
        AssetFileEntry entry = Create("Presentation.ishader");
        GraphDocument graph = m_source.Read(entry.assetPath).document;
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        byte[] beforeDefinition = m_serialization.Serialize(m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context), context);
        string beforeHash = m_shaderGraphArtifact.GetSemanticHash(
            m_shaderGraphArtifact.Encode(graph, new Dictionary<GraphNodeID, byte[]>(), m_serialization),
            m_serialization
        );
        var id = new ShaderPropertyID("stable.tint");
        Assert.True(m_shaderParameterMetadata.Read(graph, id, m_serialization, context).visible);
        m_shaderParameterMetadata.Write(
            graph,
            id,
            new ShaderParameterPresentation()
            {
                group = "Surface",
                description = "Linear tint",
                visible = false,
                hasRange = true,
                minimum = -2,
                maximum = 8
            },
            m_serialization,
            context
        );
        GraphDocument restored = m_graphCodec.Decode(m_graphCodec.Encode(graph, m_serialization), m_serialization);
        ShaderParameterPresentation presentation = m_shaderParameterMetadata.Read(restored, id, m_serialization, context);
        Assert.Equal("Surface", presentation.group);
        Assert.Equal("Linear tint", presentation.description);
        Assert.False(presentation.visible);
        Assert.True(presentation.hasRange);
        Assert.Equal(-2, presentation.minimum);
        Assert.Equal(8, presentation.maximum);
        presentation.group = "Detached";
        Assert.Equal("Surface", m_shaderParameterMetadata.Read(restored, id, m_serialization, context).group);
        Assert.Equal(
            beforeDefinition,
            m_serialization.Serialize(m_shaderGraphDocument.ReadDefinition(restored, m_serialization, context), context)
        );
        Assert.Equal(
            beforeHash,
            m_shaderGraphArtifact.GetSemanticHash(
                m_shaderGraphArtifact.Encode(restored, new Dictionary<GraphNodeID, byte[]>(), m_serialization),
                m_serialization
            )
        );
    }

    [Fact]
    public void ParameterPresentationRejectsInvalidBoundsBeforeMutatingTheGraph()
    {
        GraphDocument graph = m_source.Read(Create("Range.ishader").assetPath).document;
        byte[] before = m_graphCodec.Encode(graph, m_serialization);
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        foreach ((double, double) range in new[]
        {
            (double.NaN, 1d),
            (0d, double.PositiveInfinity),
            (2d, 1d),
            (-1e100, 0d),
            (0d, 1e100)
        }

        ) {
            Assert.Throws<ArgumentException>(
                () => m_shaderParameterMetadata.Write(
                    graph,
                    new ShaderPropertyID("range"),
                    new ShaderParameterPresentation() { hasRange = true, minimum = range.Item1, maximum = range.Item2 },
                    m_serialization,
                    context
                )
            );
        }
        Assert.Equal(before, m_graphCodec.Encode(graph, m_serialization));
    }

    [Fact]
    public void FormatPlacesOutputsOnTheRightWithoutChangingShaderSemanticsAndIsUndoable()
    {
        AssetFileEntry entry = Create("Format.ishader");
        SelectAndOpen(entry);
        GraphDocumentController controller = Controller(entry);
        GraphDocument reversed = controller.document.Clone();
        foreach (GraphNodeRecord node in reversed.nodes)
        {
            node.position = node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID
                            ? new GraphPosition(0, node.position.y)
                            : new GraphPosition(900, node.position.y);
        }
        controller.ReplaceDocument(reversed, "Reverse Shader Layout");
        byte[] before = m_graphCodec.Encode(controller.document, m_serialization);
        string semantic = m_shaderGraphArtifact.GetSemanticHash(
            m_shaderGraphArtifact.Encode(controller.document, new Dictionary<GraphNodeID, byte[]>(), m_serialization),
            m_serialization
        );
        Assert.True(
            m_runtime.interactions.For("panel/rendering.shader-editor", entry).Execute(
                ShaderActionIDs.FORMAT,
                CaptureGraphSelection(entry)
            ).accepted
        );
        GraphNodeRecord[] outputs = controller.document.nodes
            .Where(static node => node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            .ToArray();
        Assert.All(
            outputs,
            output => Assert.True(
                output.position.x > controller.document.nodes
                    .Where(
                        node => (
                            node.id != output.id
                            && m_shaderGraphDocument.Read(
                                node,
                                "stage",
                                string.Empty,
                                m_serialization,
                                m_assetSerializationContext.Create(m_assets)
                            ) == output.id.value
                        )
                    )
                    .Max(static node => node.position.x)
            )
        );
        Assert.Equal(
            semantic,
            m_shaderGraphArtifact.GetSemanticHash(
                m_shaderGraphArtifact.Encode(controller.document, new Dictionary<GraphNodeID, byte[]>(), m_serialization),
                m_serialization
            )
        );
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(before, m_graphCodec.Encode(controller.document, m_serialization));
    }

    [Fact]
    public void DeleteActionRemovesTheSelectedComputeStageAndItsDeclarationsAsOneUndo()
    {
        AssetFileEntry entry = Create("Delete.ishader");
        SelectAndOpen(entry);
        EditorInteraction interaction = m_runtime.interactions.For("panel/rendering.shader-editor", entry);
        Assert.True(interaction.Execute(ShaderActionIDs.CREATE_OUTPUT, CaptureOutput(entry, ShaderStage.Compute)).accepted);
        Assert.False(interaction.Execute(ShaderActionIDs.CREATE_OUTPUT, CaptureOutput(entry, ShaderStage.Compute)).accepted);
        GraphDocumentController controller = Controller(entry);
        GraphNodeRecord output = controller.document.nodes.Last();
        var input = new GraphNodeRecord(new GraphNodeID("compute-parameter"), "inno.shader.stage-input");
        input.SetValue(
            "stage",
            m_shaderGraphDocument.Encode(output.id.value, m_serialization, m_assetSerializationContext.Create(m_assets))
        );
        GraphDocument graph = controller.document.Clone();
        graph.AddNode(input);
        graph = m_shaderGraphBindings.ChangeInput(
            graph,
            input.id,
            new ShaderGraphInputSettings() { id = "computeParameter", kind = ShaderIrInputKind.Uniform },
            m_serialization,
            m_assetSerializationContext.Create(m_assets)
        );
        controller.ReplaceDocument(graph, "Add Compute Parameter");
        byte[] before = m_graphCodec.Encode(controller.document, m_serialization);
        ShaderGraphSelection selection = CaptureGraphSelection(entry, output.id);
        Assert.True(interaction.Query(ShaderActionIDs.DELETE, selection).canExecute);
        Assert.True(interaction.Query(ShaderActionIDs.CUT, selection).canExecute);
        Assert.True(interaction.Execute(ShaderActionIDs.DELETE, selection).succeeded);
        Assert.Null(controller.document.FindNode(output.id));
        Assert.Null(controller.document.FindNode(input.id));
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(
            controller.document,
            m_serialization,
            m_assetSerializationContext.Create(m_assets)
        );
        Assert.Single(definition.passes);
        Assert.DoesNotContain(definition.properties, property => property.id.value == "computeParameter");
        using var nodes = new ShaderNodeCompilerRegistry(m_types);
        Assert.True(
            new ShaderGraphProgramCompiler(nodes).Lower(
                controller.document,
                "bgfx",
                new Dictionary<GraphNodeID, ShaderSourceModuleAnalysis>(),
                m_serialization,
                m_assetSerializationContext.Create(m_assets)
            ).succeeded
        );
        Tick();
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(before, m_graphCodec.Encode(controller.document, m_serialization));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(controller.document.FindNode(output.id));
    }

    [Fact]
    public void CutAndPasteStageKeepsItsContentsAndDoesNotCreateDuplicatePassDeclarations()
    {
        AssetFileEntry entry = Create("Clipboard.ishader");
        SelectAndOpen(entry);
        EditorInteraction interaction = m_runtime.interactions.For("panel/rendering.shader-editor", entry);
        Assert.True(interaction.Execute(ShaderActionIDs.CREATE_OUTPUT, CaptureOutput(entry, ShaderStage.Compute)).accepted);
        GraphDocumentController controller = Controller(entry);
        GraphNodeID stage = controller.document.nodes.Last().id;
        GraphNodeID child = controller.AddNode(
            "inno.shader.constant",
            new GraphPosition(10, 20),
            new Dictionary<string, GraphSerializedValue>
            {
                ["stage"] = m_shaderGraphDocument.Encode(stage.value, m_serialization, m_assetSerializationContext.Create(m_assets))
            }
        );
        EditorActionResult cut = interaction.Execute(ShaderActionIDs.CUT, CaptureGraphSelection(entry, stage));
        Assert.True(cut.succeeded, cut.message);
        Assert.Null(controller.document.FindNode(child));
        ShaderGraphSelection destination = CaptureGraphSelection(entry);
        var paste = new ShaderGraphPaste
        {
            documentID = destination.documentID,
            revision = destination.revision,
            data = Convert.FromBase64String(cut.values["clipboard"]),
            sourceAssetID = Guid.Parse(cut.values["sourceAssetID"])
        };
        Assert.True(interaction.Execute(ShaderActionIDs.PASTE, paste).succeeded);
        Assert.Null(controller.document.FindNode(child));
        Assert.Equal(
            2,
            controller.document.nodes.Count(
                node => node.definitionID == "inno.shader.stage-output" && ReadStage(node).stage != ShaderStage.Compute
            )
        );
        GraphNodeRecord pasted = controller.document.nodes.Single(
            node => node.definitionID == "inno.shader.stage-output" && ReadStage(node).stage == ShaderStage.Compute
        );
        Assert.Contains(
            controller.document.nodes,
            node => (
                m_shaderGraphDocument.Read(
                    node,
                    "stage",
                    string.Empty,
                    m_serialization,
                    m_assetSerializationContext.Create(m_assets)
                ) == pasted.id.value
            )
        );
        Assert.False(interaction.Execute(ShaderActionIDs.DUPLICATE, CaptureGraphSelection(entry, pasted.id)).accepted);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(
            controller.document,
            m_serialization,
            m_assetSerializationContext.Create(m_assets)
        );
        Assert.Equal(2, definition.passes.Length);
        Assert.Equal(2, definition.passes.Select(pass => pass.name).Distinct().Count());
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Single(
            m_shaderGraphDocument.ReadDefinition(controller.document, m_serialization, m_assetSerializationContext.Create(m_assets)).passes
        );
        ShaderGraphStageSettings ReadStage(GraphNodeRecord node)
            => m_shaderGraphDocument.Read(
                node,
                "settings",
                new ShaderGraphStageSettings(),
                m_serialization,
                m_assetSerializationContext.Create(m_assets)
            );
    }

    [Fact]
    public void SourceNodeUsesAssetIdentityAndDisconnectCommitsOneUndoWithoutSaving()
    {
        AssetPath source = CreateFunction("Evaluate", "Secondary");
        AssetFileEntry entry = Create("Source.ishader");
        SelectAndOpen(entry);
        EditorInteraction interaction = m_runtime.interactions.For("panel/rendering.shader-editor", entry);
        Assert.True(m_assets.TryGetInfo(source, out AssetInfo? info));
        ShaderGraphSelection destination = CaptureGraphSelection(entry);
        var creation = new ShaderNodeCreation
        {
            documentID = destination.documentID,
            revision = destination.revision,
            nodeID = "source-evaluate",
            definitionID = "inno.shader.source",
            sourceID = info!.persistentID,
            function = "Evaluate"
        };
        Assert.True(interaction.Execute(ShaderActionIDs.CREATE_NODE, creation).succeeded);
        GraphDocumentController controller = Controller(entry);
        GraphNodeRecord node = controller.document.nodes.Single(node => node.definitionID == "inno.shader.source");
        Assert.Equal(
            info.persistentID,
            m_shaderGraphDocument.Read(node, "sourceId", Guid.Empty, m_serialization, m_assetSerializationContext.Create(m_assets))
        );
        Assert.Equal(
            "Evaluate",
            m_shaderGraphDocument.Read(node, "function", string.Empty, m_serialization, m_assetSerializationContext.Create(m_assets))
        );
        Tick();
        using var nodes = new ShaderNodeCompilerRegistry(m_types);
        using var frontends = new ShaderSourceFrontendRegistry(m_types);
        ShaderFunctionAsset functionAsset = m_assets.Load<ShaderFunctionAsset>(source);
        ShaderSourceModuleAnalysis module = frontends.AnalyzeModule(
            m_shaderSourceBundle.Decode(m_shaderSourceBundle.Read(functionAsset, m_assets), "Evaluate", m_serialization)
        );
        IReadOnlyList<ShaderNodePort> ports = nodes.DescribePorts(
            node,
            m_serialization,
            m_assetSerializationContext.Create(m_assets),
            module,
            functionAsset.implementationId,
            null
        );
        Assert.Contains(ports, port => port.direction == GraphPortDirection.Input);
        Assert.Contains(ports, port => port.direction == GraphPortDirection.Output);
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument draft = documents!.Open(entry);
        ShaderGraphLabels labels = documents.ReadLabels(controller.document, documents.Inspect(draft));
        Assert.Equal("Input", labels.ports[new GraphEndpoint(node.id, new GraphPortID("input.input"))]);
        Assert.Equal("Result", labels.ports[new GraphEndpoint(node.id, new GraphPortID("return"))]);
        GraphNodeID constant = controller.AddNode("inno.shader.constant", new GraphPosition(0, 0));
        GraphDocument candidate = controller.document.Clone();
        var edge = new GraphEdgeRecord(
            new GraphEdgeID("source-link"),
            new GraphEndpoint(constant, new GraphPortID("value")),
            new GraphEndpoint(node.id, new GraphPortID(ports.First(port => port.direction == GraphPortDirection.Input).id))
        );
        candidate.AddEdge(edge);
        controller.ReplaceDocument(candidate, "Connect Source");
        Assert.True(interaction.Execute(ShaderActionIDs.DISCONNECT, CaptureGraphSelection(entry, node.id)).succeeded);
        Assert.DoesNotContain(controller.document.edges, value => value.id == edge.id);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Contains(controller.document.edges, value => value.id == edge.id);
        Assert.Null(m_source.Read(entry.assetPath).document.FindNode(node.id));

        Assert.True(documents.TryGetSourceFunctionFile(node, out AssetFileEntry sourceFile));
        Assert.Equal(source, sourceFile.assetPath);
        string sourcePath = Path.Combine(m_root, "Assets", source.localPath);
        var renamed = new GraphEndpoint(node.id, new GraphPortID("input.tint"));
        File.WriteAllText(sourcePath, "float Evaluate(float tint) { return tint; }\nfloat Secondary(float input) { return input; }");
        Assert.True(m_assets.Import(source));
        ShaderGraphInspection renamedPorts = documents.Inspect(draft);
        Assert.Contains(edge.input, renamedPorts.missingPorts);
        Assert.DoesNotContain(renamed, renamedPorts.missingPorts);
        Assert.Contains(renamedPorts.ports[node.id], port => port.id == renamed.portID.value);
        Assert.Contains(controller.document.edges, value => value.id == edge.id && value.input == edge.input);

        File.WriteAllText(sourcePath, "\n\nfloat Evaluate(float !) { return 0.0; }");
        AssetImportSettingsSnapshot settings = m_assets.GetImportSettings(source);
        Assert.False(m_assets.SaveImportSettings(source, settings.value, settings.fingerprint));
        Assert.True(documents.TryGetSourceFunctionFile(node, out sourceFile));
        Assert.Equal(source, sourceFile.assetPath);
        Assert.Contains("Function.ishadersource:3:", documents.Inspect(draft).nodeErrors[node.id]);

        File.WriteAllText(sourcePath, "float Evaluate(float input) { return input; }\nfloat Secondary(float input) { return input; }");
        Assert.True(m_assets.Import(source));
        ShaderGraphInspection repaired = documents.Inspect(draft);
        Assert.DoesNotContain(edge.input, repaired.missingPorts);
        Assert.DoesNotContain(node.id, repaired.nodeErrors.Keys);
        Assert.Contains(controller.document.edges, value => value.id == edge.id && value.input == edge.input);

        GraphDocument malformed = controller.document.Clone();
        GraphNodeRecord malformedNode = malformed.FindNode(node.id)!;
        documents.WriteNodeValue(malformedNode, "sourceId", "not an asset ID");
        controller.ReplaceDocument(malformed, "Break Source Reference");
        Assert.Contains(node.id, documents.Inspect(draft).nodeErrors.Keys);
        Assert.False(documents.TryGetSourceFunctionFile(malformedNode, out _));
    }

    [Fact]
    public void ShaderFunctionTextUsesSharedDraftHistoryAndProtectsExternalEdits()
    {
        AssetPath path = CreateFunction("Evaluate");
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderFunctionDocuments? documents));
        Guid assetID = documents!.drafts.Open(path);
        Assert.Equal(assetID, documents.drafts.Open(path));
        AssetDraftDocuments<string>.Draft draft = documents.drafts.GetDraft(assetID);
        string original = documents.drafts.Read(assetID);
        string filename = Path.Combine(m_root, "Assets", path.localPath);
        const string UPDATED = "float Evaluate(float tone) { return tone; }";
        var edit = new AssetDraftEdit { entries = [documents.drafts.CaptureAssignment(assetID, UPDATED, draft.revision)] };
        Assert.True(m_runtime.interactions.Execute(m_runtime.interactions.CreateRequest(ShaderActionIDs.EDIT_SOURCE_TEXT, edit)).succeeded);
        Assert.True(draft.isDirty);
        Assert.Equal(original, File.ReadAllText(filename));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(original, documents.drafts.Read(assetID));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(UPDATED, documents.drafts.Read(assetID));

        const string EXTERNAL = "float Evaluate(float external) { return external; }";
        File.WriteAllText(filename, EXTERNAL);
        Assert.False(m_runtime.interactions.documents.Save(draft.documentID));
        Assert.Equal(EXTERNAL, File.ReadAllText(filename));
        Assert.Equal(UPDATED, documents.drafts.Read(assetID));
        Assert.Contains("changed externally", draft.error);
        Assert.True(m_runtime.interactions.documents.Revert(draft.documentID));
        Assert.Equal(EXTERNAL, documents.drafts.Read(assetID));

        edit.entries = [documents.drafts.CaptureAssignment(assetID, UPDATED, draft.revision)];
        Assert.True(m_runtime.interactions.Execute(m_runtime.interactions.CreateRequest(ShaderActionIDs.EDIT_SOURCE_TEXT, edit)).succeeded);
        Assert.True(m_runtime.interactions.documents.Save(draft.documentID));
        Tick();
        Assert.Equal(UPDATED, File.ReadAllText(filename));
        Assert.False(draft.isDirty);
        Assert.True(m_assets.TryLoad<ShaderFunctionAsset>(assetID, out _));
    }

    [Fact]
    public void CodeEditorAnalyzesUnsavedShaderTextAndRejectsAnOldRevision()
    {
        AssetPath path = CreateFunction("Evaluate");
        IEditorInteractionHost interactions = m_runtime.interactions;
        Assert.True(interactions.TryGetModule(out ShaderFunctionDocuments? documents));
        Guid assetID = documents!.drafts.Open(path);
        EditorDocumentContext document = Assert.Single(interactions.documents.documents, item => item.assetID == assetID);
        IEditorTextDocumentProvider provider = Assert.IsAssignableFrom<IEditorTextDocumentProvider>(
            m_editorTextDocuments.Find(interactions, document)
        );
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? original));
        EditorTextAnalysis analysis = Assert.IsType<EditorTextAnalysis>(m_editorTextLanguages.Analyze(interactions, original!));
        Assert.Contains(analysis.symbols, static item => item.name == "Evaluate" && item.description.Contains("float"));
        Assert.Empty(analysis.diagnostics);

        const string BROKEN = "\nfloat Evaluate(float !) { return 0.0; }";
        Assert.True(interactions.Execute(provider.CreateEdit(original!, BROKEN)!).succeeded);
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? updated));
        EditorTextAnalysis broken = Assert.IsType<EditorTextAnalysis>(m_editorTextLanguages.Analyze(interactions, updated!));

        Assert.Contains(broken.diagnostics, static item => item.isError && item.range.offset > 0);
        Assert.False(interactions.Execute(provider.CreateEdit(original!, original!.text)!).succeeded);
        Assert.True(interactions.history.Undo().succeeded);
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? restored));
        Assert.Equal(original!.text, restored!.text);
    }

    [Fact]
    public void CodeEditorIgnoresLeadingPreambleWithoutMovingDraftDiagnostics()
    {
        AssetPath path = CreateFunction("Evaluate");
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.shader-source",
            path.ToString(),
            "\uFEFFfloat Evaluate(float input) { return input; }",
            false,
            true,
            string.Empty
        );
        IEditorInteractionHost interactions = m_runtime.interactions;
        EditorTextAnalysis valid = Assert.IsType<EditorTextAnalysis>(m_editorTextLanguages.Analyze(interactions, snapshot));
        Assert.Empty(valid.diagnostics);
        Assert.Contains(valid.symbols, static symbol => symbol.name == "Evaluate");
        Assert.Contains(valid.spans, span => span.style == m_editorTextStyles.delimiterStyle && snapshot.text[span.range.offset] == '{');

        const string BROKEN = "float Evaluate(float !) { return 0.0; }";
        EditorTextSnapshot plain = snapshot with { text = BROKEN };
        EditorTextSnapshot preamble = snapshot with { text = "\uFEFF" + BROKEN };
        EditorTextAnalysis plainResult = Assert.IsType<EditorTextAnalysis>(m_editorTextLanguages.Analyze(interactions, plain));
        Assert.Contains(plainResult.spans, span => span.style == m_editorTextStyles.numberStyle && span.range.length == 3);
        EditorTextAnalysis preambleResult = Assert.IsType<EditorTextAnalysis>(m_editorTextLanguages.Analyze(interactions, preamble));
        EditorTextDiagnostic diagnostic = Assert.Single(plainResult.diagnostics);
        Assert.True(diagnostic.range.offset >= 0);
        Assert.Equal(diagnostic.range.offset + 1, Assert.Single(preambleResult.diagnostics).range.offset);
    }

    [Fact]
    public void CodeEditorRefreshesIncludedSourceWithoutChangingTheRootRevision()
    {
        AssetPath root = CreateFunction("Evaluate");
        var include = new AssetPath(new AssetSourceID(), "Include.ishadersource");
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.shader-source",
            root.ToString(),
            "#include \"Include.ishadersource\"\nfloat Evaluate(float input) { return input; }",
            false,
            true,
            string.Empty
        );
        IEditorInteractionHost interactions = m_runtime.interactions;
        var cache = new EditorTextAnalysisCache();
        Assert.True(cache.Update(interactions, snapshot));
        Assert.Contains(cache.analysis!.diagnostics, static diagnostic => diagnostic.isError);
        Assert.False(cache.Update(interactions, snapshot));

        File.WriteAllText(Path.Combine(m_root, "Assets", include.localPath), "float Helper(float input) { return input; }");
        _ = m_assets.Import(include);
        bool imported = m_assets.SaveImportSettings(
            include,
            new ShaderSourceImportSettings
            {
                languageId = "inno.shader-language.bgfx-sc",
                implementationId = "bgfx",
                exports = ["Helper"]
            },
            m_assets.GetImportSettings(include).fingerprint
        );
        Assert.True(imported);

        Assert.True(cache.Update(interactions, snapshot));
        Assert.Empty(cache.analysis!.diagnostics);
        Assert.Contains(cache.analysis.symbols, static symbol => symbol.name == "Evaluate");
    }

    [Fact]
    public void SourceLibrariesPreserveTheirNestedCreationCatalog()
    {
        AssetPath source = CreateFunction("Evaluate");
        AssetImportSettingsSnapshot snapshot = m_assets.GetImportSettings(source);
        ShaderSourceImportSettings settings = Assert.IsType<ShaderSourceImportSettings>(snapshot.value);
        settings.catalogPath = "Rendering 2D/Post Processing";
        settings.catalogOrder = 400;
        Assert.True(m_assets.SaveImportSettings(source, settings, snapshot.fingerprint));
        ShaderFunctionAsset imported = m_assets.Load<ShaderFunctionAsset>(source);
        Assert.Equal("Rendering 2D/Post Processing", imported.catalogPath);
        Assert.Equal(400, imported.catalogOrder);
    }

    [Fact]
    public void FormatOrdersSourcesByDestinationPortsToAvoidInputWireCrossings()
    {
        AssetFileEntry entry = Create("Crossings.ishader");
        SelectAndOpen(entry);
        var graph = new GraphDocument();
        var top = new GraphNodeRecord(new GraphNodeID("top"), "inno.shader.constant")
        {
            position = new(800, 600)
        };
        var middle = new GraphNodeRecord(new GraphNodeID("middle"), "inno.shader.constant")
        {
            position = new(800, 400)
        };
        var bottom = new GraphNodeRecord(new GraphNodeID("bottom"), "inno.shader.constant")
        {
            position = new(800, 200)
        };
        var evaluate = new GraphNodeRecord(new GraphNodeID("evaluate"), "inno.shader.construct")
        {
            position = new(400, 300)
        };
        evaluate.SetValue("type", m_shaderGraphDocument.Encode("float3", m_serialization, m_emptyContext));
        var output = new GraphNodeRecord(new GraphNodeID("output"), "tests-output")
        {
            position = new(0, 300)
        };
        foreach (GraphNodeRecord node in new[]
        {
            top,
            middle,
            bottom,
            evaluate,
            output
        }

        ) {
            graph.AddNode(node);
        }
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("top-edge"),
                new GraphEndpoint(top.id, new GraphPortID("value")),
                new GraphEndpoint(evaluate.id, new GraphPortID("component.0"))
            )
        );
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("middle-edge"),
                new GraphEndpoint(middle.id, new GraphPortID("value")),
                new GraphEndpoint(evaluate.id, new GraphPortID("component.1"))
            )
        );
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("bottom-edge"),
                new GraphEndpoint(bottom.id, new GraphPortID("value")),
                new GraphEndpoint(evaluate.id, new GraphPortID("component.2"))
            )
        );
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("result-edge"),
                new GraphEndpoint(evaluate.id, new GraphPortID("value")),
                new GraphEndpoint(output.id, new GraphPortID("color"))
            )
        );
        GraphDocumentController controller = Controller(entry);
        controller.ReplaceDocument(graph, "Prepare crossing layout");
        Assert.True(
            m_runtime.interactions.For("panel/rendering.shader-editor", entry).Execute(
                ShaderActionIDs.FORMAT,
                CaptureGraphSelection(entry)
            ).accepted
        );
        GraphDocument formatted = controller.document;
        Assert.True(formatted.FindNode(top.id)!.position.y < formatted.FindNode(middle.id)!.position.y);
        Assert.True(formatted.FindNode(middle.id)!.position.y < formatted.FindNode(bottom.id)!.position.y);
        Assert.True(formatted.FindNode(top.id)!.position.x < formatted.FindNode(evaluate.id)!.position.x);
        Assert.True(formatted.FindNode(evaluate.id)!.position.x < formatted.FindNode(output.id)!.position.x);
    }

    private ShaderOutputCreation CaptureOutput(
        AssetFileEntry entry,
        ShaderStage stage
    ) {
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument source = documents!.Open(entry);
        return new ShaderOutputCreation
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            nodeID = Guid.NewGuid().ToString("N"),
            stage = stage
        };
    }

    private ShaderGraphSelection CaptureGraphSelection(
        AssetFileEntry entry,
        params GraphNodeID[] nodes
    ) {
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        ShaderDocument source = documents!.Open(entry);
        return new ShaderGraphSelection
        {
            documentID = source.documentID,
            revision = documents.Read(source).token,
            nodeIDs = nodes.Select(static node => node.value).ToArray()
        };
    }
}
