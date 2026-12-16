using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Testing.Editor.Native;

namespace Inno.Editor.PlayMode.Tests;

public sealed class MissingSceneSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Acceptance", "Workflows")]
    public async Task UnavailableSourceKeepsAssignmentEditsAndIdentityUntilRecovery(bool edited)
    {
        using var host = new NativeProjectPanelHost(typeof(MissingSceneSourceTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject value = scene.CreateObject("Retained object");
        string path = host.workspace.Save(scene, string.Empty);
        string physical = Path.Combine(host.projectRoot, "Assets", path);
        byte[] source = File.ReadAllBytes(physical);
        byte[] metadata = File.ReadAllBytes(physical + ".imeta");
        Guid id = host.assets.Load<SceneAsset>(AssetPath.Project(path)).identity.persistentID;
        if (edited)
        {
            value.name = "Unsaved edit";
        }
        File.Delete(physical);
        Assert.True(host.workspace.TryGetSourcePath(scene, out string pendingPath));
        Assert.Equal(path, pendingPath);
        host.assets.Rescan();
        Assert.True(host.workspace.IsDirty(scene));
        Assert.True(host.workspace.TryGetSourcePath(scene, out string knownPath));
        Assert.Equal(path, knownPath);
        Assert.Throws<InvalidOperationException>(() => host.workspace.Save(scene, string.Empty));
        Assert.False(File.Exists(physical));
        Assert.Equal(edited ? "Unsaved edit" : "Retained object", value.name);
        File.WriteAllBytes(physical, source);
        File.WriteAllBytes(physical + ".imeta", metadata);
        host.assets.Rescan();
        Thread.Sleep(120);
        Assert.True(host.workspace.TryGetSourcePath(scene, out string recovered));
        Assert.Equal(path, recovered);
        Assert.Equal(id, host.assets.Load<SceneAsset>(AssetPath.Project(path)).identity.persistentID);
        Assert.Equal(edited, host.workspace.IsDirty(scene));
        host.assets.Move(AssetPath.Project(path), AssetPath.Project("Recovered.iscene"));
        Assert.True(host.workspace.TryGetSourcePath(scene, out string renamed));
        Assert.Equal("Recovered.iscene", renamed);
        Assert.Equal("Recovered.iscene", host.workspace.Save(scene, string.Empty));
        SceneQueries queries = host.runtime.context.modules.Get<SceneQueries>();
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))
        );
        Assert.Equal(SceneEditStatus.Applied, (await host.edits.CloseSceneAsync(snapshot)).status);
        GameScene reopened = host.workspace.Open("Recovered.iscene");
        Assert.Equal(edited ? "Unsaved edit" : "Retained object", Assert.Single(reopened.GetObjects()).name);
        Assert.False(host.workspace.IsDirty(reopened));
        Assert.Equal(id, host.assets.Load<SceneAsset>(AssetPath.Project("Recovered.iscene")).identity.persistentID);
    }

    [Fact]
    [Trait("Acceptance", "Workflows")]
    public async Task ExplicitSaveToAnotherDirectoryDoesNotRecreateTheMissingAssignedSource()
    {
        using var host = new NativeProjectPanelHost(typeof(MissingSceneSourceTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject value = scene.CreateObject("Retained object");
        string original = host.workspace.Save(scene, string.Empty);
        string physical = Path.Combine(host.projectRoot, "Assets", original);
        Guid originalID = host.assets.Load<SceneAsset>(AssetPath.Project(original)).identity.persistentID;
        File.Delete(physical);
        host.assets.Rescan();
        Assert.True(host.workspace.IsDirty(scene));
        host.assets.CreateDirectory(AssetPath.Project("Recovery"));
        value.name = "Saved elsewhere";
        string replacement = host.workspace.SaveToDirectory(scene, "Recovery");
        Assert.StartsWith("Recovery/", replacement, StringComparison.Ordinal);
        Assert.False(File.Exists(physical));
        Assert.True(host.workspace.TryGetSourcePath(scene, out string assigned));
        Assert.Equal(replacement, assigned);
        Assert.NotEqual(originalID, host.assets.Load<SceneAsset>(AssetPath.Project(replacement)).identity.persistentID);
        Assert.False(host.workspace.IsDirty(scene));
        SceneQueries queries = host.runtime.context.modules.Get<SceneQueries>();
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))
        );
        Assert.Equal(SceneEditStatus.Applied, (await host.edits.CloseSceneAsync(snapshot)).status);
        GameScene reopened = host.workspace.Open(replacement);
        Assert.Equal("Saved elsewhere", Assert.Single(reopened.GetObjects()).name);
    }
}
