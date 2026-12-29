using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene.Layers;

namespace Inno.Scene.Tests;

public sealed partial class SceneSerializationTests
{
    [Fact]
    public void CompleteSceneCapturesObserveAllOwnedMetadataTransformAndStructureWrites()
    {
        var scene = new GameScene("Capture coverage");
        World.LoadScene(scene);
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        SerializationSnapshot snapshot = m_serialization.CaptureSnapshot(scene, m_serializationContext);
        Action[] mutations =
        [
            () => scene.name = "Changed scene",
            () => first.name = "Changed object",
            () => first.tag = "Player",
            () => first.layer = new GameLayer(4),
            () => first.SetActive(false),
            () => first.transform.localPosition = new Vector3(2, 3, 4),
            () => first.transform.localRotation = new Quaternion(0.2f, 0.1f, 0, 0.9f),
            () => first.transform.localScale = new Vector3(2, 3, 4),
            () => first.transform.worldPosition = new Vector3(5, 6, 7),
            () => first.transform.worldRotation = new Quaternion(0, 0.3f, 0.1f, 0.8f),
            () => first.transform.worldScale = new Vector3(3, 4, 5),
            () => second.transform.SetParent(first.transform),
            () => second.transform.SetWorldTransform(new Vector3(1, 2, 3), Quaternion.identity, Vector3.ONE),
            () => second.transform.SetParent(null),
            () => second.transform.SetSiblingIndex(0),
            () => first.AddComponent<OrderComponentA>(),
            () => first.AddComponent<OrderComponentB>(),
            () => first.SetComponentIndex(first.GetComponent<OrderComponentB>(), 1),
            () => first.RemoveComponent(first.GetComponent<OrderComponentA>()),
            () => scene.AddSystem<OrderSerializationSystemA>(),
            () => scene.AddSystem<OrderSerializationSystemB>(),
            () => scene.GetSystems().OfType<OrderSerializationSystemA>().Single().enabled = false,
            () => scene.SetSystemIndex(scene.GetSystems().OfType<OrderSerializationSystemB>().Single(), 0),
            () => scene.RemoveSystem(scene.GetSystems().OfType<OrderSerializationSystemA>().Single()),
            () => scene.CreateObject("Added object"),
            () => scene.DestroyObject(second)
        ];
        foreach (Action mutate in mutations)
        {
            byte[] before = snapshot.ToArray();
            mutate();
            snapshot = m_serialization.CaptureSnapshot(scene, m_serializationContext, snapshot);
            Assert.NotEqual(before, snapshot.ToArray());
            Assert.Equal(m_serialization.Serialize(scene, m_serializationContext), snapshot.ToArray());
            Assert.Same(snapshot, m_serialization.CaptureSnapshot(scene, m_serializationContext, snapshot));
        }
    }

    [Fact]
    public void DetachedComponentEditsInvalidateOnlyThePreviousSerializedState()
    {
        var scene = new GameScene("Detached behavior");
        World.LoadScene(scene);
        GameObject owner = scene.CreateObject("Player");
        var type = new TypeRef(Guid.NewGuid());
        MissingGameBehavior behavior = scene.AttachSerializedComponent(owner, type, "Player", [1, 2]);
        SerializationSnapshot before = m_serialization.CaptureSnapshot(scene, m_serializationContext);
        Assert.Same(before, m_serialization.CaptureSnapshot(scene, m_serializationContext, before));
        behavior.ReplaceSerializedState([1, 3]);
        SerializationSnapshot edited = m_serialization.CaptureSnapshot(scene, m_serializationContext, before);
        Assert.NotEqual(before.ToArray(), edited.ToArray());
        Assert.Equal(m_serialization.Serialize(scene, m_serializationContext), edited.ToArray());
        behavior.ReplaceSerializedState([1, 2]);
        SerializationSnapshot restored = m_serialization.CaptureSnapshot(scene, m_serializationContext, edited);
        Assert.Equal(before.ToArray(), restored.ToArray());
    }

    [Fact]
    public void UntrackedPluginPropertiesAndObjectReferencesRemainAuthoritativelyCaptured()
    {
        var scene = new GameScene("Untracked state");
        World.LoadScene(scene);
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        ReferenceComponent component = first.AddComponent<ReferenceComponent>();
        SerializationSnapshot before = m_serialization.CaptureSnapshot(scene, m_serializationContext);
        component.value = 12;
        component.targetObject = second;
        SerializationSnapshot changed = m_serialization.CaptureSnapshot(scene, m_serializationContext, before);
        Assert.NotEqual(before.ToArray(), changed.ToArray());
        Assert.Equal(m_serialization.Serialize(scene, m_serializationContext), changed.ToArray());
        component.value = 0;
        component.targetObject = null;
        SerializationSnapshot restored = m_serialization.CaptureSnapshot(scene, m_serializationContext, changed);
        Assert.Equal(before.ToArray(), restored.ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference CaptureAndRemoveSystem(GameScene scene)
    {
        OrderSerializationSystemA system = scene.AddSystem<OrderSerializationSystemA>();
        SerializationSnapshot snapshot = m_serialization.CaptureSnapshot(scene, m_serializationContext);
        Assert.Equal(m_serialization.Serialize(scene, m_serializationContext), snapshot.ToArray());
        Assert.True(scene.RemoveSystem(system));
        return new WeakReference(system);
    }
}
