using System;
using System.IO;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Runtime;

namespace Inno.Editor.Hosting.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ShaderDocumentsSaveInspectAndReopenWithoutCreatingPresentation()
    {
        EngineHost? engine = null;
        using EditorHost host = EditorHost.Open(CreateOptions(value => engine = value));
        Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
        AssetPath path = AssetPath.Project("Headless.ishader");
        var graph = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("value"), "inno.shader.constant");
        graph.AddNode(node);
        File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), GraphDocumentCodec.Encode(graph, engine!.serialization));
        host.project.assets.Rescan();
        _ = host.project.assets.Import(path);
        Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        ShaderDocument source = documents!.Open(entry);
        GraphDocumentController controller = documents.Controller(source);
        ShaderGraphInspection inspection = documents.Inspect(source);
        Assert.Equal("value", Assert.Single(inspection.ports[node.id]).id);
        Assert.Empty(inspection.nodeErrors);
        Assert.False(controller.isDirty);
        GraphDocument changed = controller.document.Clone();
        changed.FindNode(node.id)!.position = new(140, 90);
        controller.ReplaceDocument(changed, "Move source node");
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(new GraphPosition(), controller.document.FindNode(node.id)!.position);
        Assert.True(host.interactions.history.Redo().succeeded);
        EditorActionRequest save = host.interactions.CreateRequest(EditorDocumentActionIDs.C_SAVE, source.documentID);
        Assert.True(host.interactions.Execute(save).succeeded);
        GraphDocument saved = GraphDocumentCodec.Decode(
            File.ReadAllBytes(Path.Combine(m_project, "Assets", path.localPath)),
            engine.serialization
        );
        Assert.Equal(new GraphPosition(140, 90), saved.FindNode(node.id)!.position);
        Assert.True(saved.FindNode(node.id)!.values.ContainsKey("inno.editor.ports"));
        Assert.True(host.interactions.documents.Close(source.documentID, EditorDocumentCloseMode.Discard));
        Assert.Throws<InvalidOperationException>(() => documents.Controller(source));
        ShaderDocument reopened = documents.Open(entry);
        Assert.NotEqual(source.documentID, reopened.documentID);
        Assert.Equal(new GraphPosition(140, 90), documents.Controller(reopened).document.FindNode(node.id)!.position);
        Assert.Equal("float", Assert.Single(inspection.ports[node.id]).type.id);
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.Contains("ImGui", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ShaderRecoverySurvivesWindowlessShutdownWithoutSavingTheSource()
    {
        AssetPath path = AssetPath.Project("Recovery.ishader");
        var nodeID = new GraphNodeID("recoverable");
        ShaderDocument retired;
        ShaderDocuments oldOwner;
        byte[] disk;
        EngineHost? engine = null;
        using (EditorHost host = EditorHost.Open(CreateOptions(value => engine = value)))
        {
            Assert.True(host.interactions.TryGetModule(out ShaderDocuments? documents));
            oldOwner = documents!;
            var graph = new GraphDocument();
            graph.AddNode(new GraphNodeRecord(nodeID, "inno.shader.constant"));
            disk = GraphDocumentCodec.Encode(graph, engine!.serialization);
            File.WriteAllBytes(Path.Combine(m_project, "Assets", path.localPath), disk);
            host.project.assets.Rescan();
            _ = host.project.assets.Import(path);
            Assert.True(host.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
            retired = documents!.Open(entry);
            GraphDocumentController controller = documents.Controller(retired);
            GraphDocument changed = controller.document.Clone();
            changed.FindNode(nodeID)!.position = new(45, 67);
            controller.ReplaceDocument(changed, "Unsaved Shader edit");
        }
        Assert.Throws<InvalidOperationException>(() => oldOwner.Controller(retired));
        Assert.Equal(disk, File.ReadAllBytes(Path.Combine(m_project, "Assets", path.localPath)));
        using EditorHost restored = EditorHost.Open(CreateOptions());
        Assert.True(restored.interactions.TryGetModule(out ShaderDocuments? owner));
        Assert.True(restored.project.assets.TryGetFileSystemEntry(path, out AssetFileEntry restoredEntry));
        ShaderDocument recovered = owner!.Open(restoredEntry);
        Assert.Equal(new GraphPosition(45, 67), owner.Controller(recovered).document.FindNode(nodeID)!.position);
        Assert.True(owner.Controller(recovered).isDirty);
        Assert.Throws<InvalidOperationException>(() => owner.Controller(retired));
    }
}
