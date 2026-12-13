using System;
using System.IO;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Shaders.Tests;

public sealed class ShaderTextReadOnlyTests : ShaderEditorFixture
{
    private readonly EditorTextDocuments m_editorTextDocuments = new();

    [Fact]
    public void MountedShaderSourceOpensReadOnlyInTheSharedCodeEditor()
    {
        AssetPath projectPath = CreateFunction("Evaluate");
        string projectRoot = Path.Combine(m_root, "Assets");
        string mountRoot = Path.Combine(m_root, "InstalledAssets");
        Directory.CreateDirectory(mountRoot);
        string source = Path.Combine(projectRoot, projectPath.localPath);
        string mountedSource = Path.Combine(mountRoot, projectPath.localPath);
        string expected = File.ReadAllText(source);
        File.Move(source, mountedSource);
        File.Move(source + ".imeta", mountedSource + ".imeta");
        var mountID = new AssetSourceID("tests.shader-read-only");
        m_assets.ReplaceSourceMounts(
            [..m_assets.sourceMounts, new AssetSourceMount(mountID, mountRoot, isReadOnly: true)]
        );

        IEditorInteractionHost interactions = m_runtime.interactions;
        Assert.True(interactions.TryGetModule(out ShaderFunctionDocuments? documents));
        var path = new AssetPath(mountID, projectPath.localPath);
        Guid assetID = documents!.drafts.Open(path);
        EditorDocumentContext document = Assert.Single(interactions.documents.documents, item => item.assetID == assetID);
        IEditorTextDocumentProvider provider = Assert.IsAssignableFrom<IEditorTextDocumentProvider>(
            m_editorTextDocuments.Find(interactions, document)
        );
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? snapshot));
        Assert.True(snapshot!.isReadOnly);
        Assert.False(snapshot.isDirty);
        Assert.Equal(expected, snapshot.text);
        Assert.Null(provider.CreateEdit(snapshot, "float Evaluate(float x) { return 0.0; }"));
        Assert.Equal(expected, File.ReadAllText(mountedSource));
    }
}
