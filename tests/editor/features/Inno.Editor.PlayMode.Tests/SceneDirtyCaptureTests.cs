using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Testing.Editor.Native;

namespace Inno.Editor.PlayMode.Tests;

public sealed class SceneDirtyCaptureTests
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();

    [Fact]
    public async Task OwnedRevisionCaptureKeepsDirtyStateExactAcrossHistoryRestoreAndDirectWrites()
    {
        using var host = new NativeProjectPanelHost(typeof(SceneDirtyCaptureTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject value = scene.CreateObject("Original");
        host.workspace.Save(scene, string.Empty);
        byte[] saved = Hash(host, scene);
        Check(false);
        Assert.True(host.runtime.interactions.TryGetModule(out SceneQueries? queries));
        Assert.True(
            (await host.edits.RenameGameObjectAsync(
                queries!.FindHierarchyTarget(EditorObjectReference.Capture(value))!,
                "Changed"
            )).succeeded
        );
        Check(true);
        Assert.True(host.runtime.interactions.history.Undo().succeeded);
        Check(false);
        Assert.True(host.runtime.interactions.history.Redo().succeeded);
        Check(true);
        Assert.True(host.runtime.interactions.history.Undo().succeeded);
        Check(false);
        Assert.True(
            (await host.edits.SetTransformAsync(
                queries.FindHierarchyTarget(EditorObjectReference.Capture(value.transform))!,
                new SceneTransformAssignment { position = new Vector3(3, 4, 5) }
            )).succeeded
        );
        Check(true);
        Assert.True(host.runtime.interactions.history.Undo().succeeded);
        Check(false);
        Assert.True(host.runtime.interactions.history.Redo().succeeded);
        Check(true);
        value.transform.localPosition = Vector3.ZERO;
        Check(false);

        void Check(bool expected)
        {
            Thread.Sleep(120);
            Assert.Equal(expected, !Hash(host, scene).AsSpan().SequenceEqual(saved));
            Assert.Equal(expected, host.workspace.IsDirty(scene));
        }
    }

    [Fact]
    public void CompleteSceneCapturesReuseOnlyUnchangedNeutralState()
    {
        using var host = new NativeProjectPanelHost(typeof(SceneDirtyCaptureTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject owner = scene.CreateObject("Owner");
        GameObject target = scene.CreateObject("Target");
        DirtyCaptureComponent component = owner.AddComponent<DirtyCaptureComponent>();
        component.target = target;
        SerializationContext context = m_assetSerializationContext.Create(
            host.assets,
            new AssetDependencyCollection(includeLastKnownPaths: false)
        );
        SerializationSnapshot before = host.serialization.CaptureSnapshot(scene, context);
        Assert.Equal(host.serialization.Serialize(scene, context), before.ToArray());
        Assert.Same(before, host.serialization.CaptureSnapshot(scene, context, before));
        component.number = 42;
        SerializationSnapshot changed = host.serialization.CaptureSnapshot(scene, context, before);
        Assert.NotSame(before, changed);
        Assert.Equal(host.serialization.Serialize(scene, context), changed.ToArray());
        Assert.Same(changed, host.serialization.CaptureSnapshot(scene, context, changed));
        component.number = 0;
        SerializationSnapshot restored = host.serialization.CaptureSnapshot(scene, context, changed);
        Assert.Equal(before.ToArray(), restored.ToArray());
        Assert.Same(restored, host.serialization.CaptureSnapshot(scene, context, restored));
    }

    [Fact]
    public void DirtyInspectionIncludesReorderedComponentSnapshots()
    {
        using var host = new NativeProjectPanelHost(typeof(SceneDirtyCaptureTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject owner = scene.CreateObject("Owner");
        DirtyCaptureComponent first = owner.AddComponent<DirtyCaptureComponent>();
        _ = owner.AddComponent<DirtyCaptureComponent>();
        host.workspace.Save(scene, string.Empty);
        byte[] saved = Hash(host, scene);
        Thread.Sleep(120);
        Assert.False(host.workspace.IsDirty(scene));
        int original = owner.GetComponentIndex(first);
        owner.SetComponentIndex(first, owner.GetComponents().Count - 1);
        Assert.False(saved.AsSpan().SequenceEqual(Hash(host, scene)));
        Thread.Sleep(120);
        Assert.True(host.workspace.IsDirty(scene));
        owner.SetComponentIndex(first, original);
        Assert.Equal(saved, Hash(host, scene));
        Thread.Sleep(120);
        Assert.False(host.workspace.IsDirty(scene));
    }

    [Fact]
    public void ExactDirtyInspectionFindsDirectFieldsConverterStateReferencesAndTopology()
    {
        using var host = new NativeProjectPanelHost(typeof(SceneDirtyCaptureTests).Assembly);
        GameScene scene = host.CreateScene();
        GameObject owner = scene.CreateObject("Owner");
        DirtyCaptureComponent component = owner.AddComponent<DirtyCaptureComponent>();
        GameObject target = scene.CreateObject("Target");
        host.workspace.Save(scene, string.Empty);
        byte[] saved = Hash(host, scene);
        Check(false);
        component.number = 7;
        Check(true);
        component.number = 0;
        Check(false);
        component.state.value = 23;
        Check(true);
        component.state.value = 0;
        Check(false);
        component.target = target;
        Check(true);
        component.target = null;
        Check(false);
        target.SetActive(false);
        Check(true);
        target.SetActive(true);
        Check(false);
        GameObject added = scene.CreateObject("Added");
        Check(true);
        scene.DestroyObject(added);
        Check(false);
        Assert.True(component.state.reads >= 10);

        void Check(bool expected)
        {
            Thread.Sleep(120);
            Assert.Equal(expected, !Hash(host, scene).AsSpan().SequenceEqual(saved));
            Assert.Equal(expected, host.workspace.IsDirty(scene));
        }
    }

    [Fact]
    public void FailedCapturePreservesTheSavedBaselineAndRecoversWithoutPublishingCleanState()
    {
        using var host = new NativeProjectPanelHost(typeof(SceneDirtyCaptureTests).Assembly);
        GameScene scene = host.CreateScene();
        DirtyCaptureComponent component = scene.CreateObject("Owner").AddComponent<DirtyCaptureComponent>();
        host.workspace.Save(scene, string.Empty);
        Thread.Sleep(120);
        Assert.False(host.workspace.IsDirty(scene));
        component.state.reject = true;
        Thread.Sleep(120);
        Assert.True(host.workspace.IsDirty(scene));
        component.state.reject = false;
        component.number = 9;
        Thread.Sleep(120);
        Assert.True(host.workspace.IsDirty(scene));
        component.number = 0;
        Thread.Sleep(120);
        Assert.False(host.workspace.IsDirty(scene));
        component.number = 17;
        host.workspace.Save(scene, string.Empty);
        Thread.Sleep(120);
        Assert.False(host.workspace.IsDirty(scene));
        component.number = 0;
        Thread.Sleep(120);
        Assert.True(host.workspace.IsDirty(scene));
    }

    private static byte[] Hash(
        NativeProjectPanelHost host,
        GameScene scene
    ) => SHA256.HashData(
        host.serialization.Serialize(
            scene,
            new AssetSerializationContext().Create(host.assets, new AssetDependencyCollection(includeLastKnownPaths: false))
        )
    );
}
