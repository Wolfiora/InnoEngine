using System;
using System.Linq;
using Xunit;
using Inno.Assets;
using Inno.Core.Identity;

namespace Inno.Scene.Tests;

public sealed partial class SceneSerializationTests
{
    [Fact]
    public void SceneDependencyTokensPreserveTheCapturedAssetType()
    {
        using var identities = new IdentityAllocator();
        var asset = new TextAsset("scene dependency");
        var detachedAsset = new BinaryAsset();
        Guid persistentID = Guid.NewGuid();
        identities.InitializePersistentIdentity(asset, persistentID);
        identities.InitializePersistentIdentity(detachedAsset, persistentID);
        Guid stableTypeID = m_types.GetTypeRef(typeof(TextAsset)).stableID;
        var scene = new GameScene("Asset dependency");
        scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>().targetAsset = asset;
        var dependencies = new AssetDependencyCollection();
        byte[] graph = m_serialization.Serialize(
            scene,
            m_serializationContext.With<IAssetReferenceResolver>(new SceneAssetResolver(detachedAsset, stableTypeID))
                .With(dependencies)
        );

        Assert.Equal(stableTypeID, Assert.Single(dependencies.dependencies).type.stableID);
        SceneManager.LoadScene(scene);
        Assert.True(SceneManager.UnloadScene(scene));
        GameScene restored = m_serialization.Deserialize<GameScene>(
            graph,
            m_serializationContext.With<IAssetReferenceResolver>(new SceneAssetResolver(asset, stableTypeID))
        );
        Assert.Same(asset, Assert.Single(restored.GetObjects()).GetComponent<PropertyReferenceProbe>().targetAsset);
    }

    [Fact]
    public void PropertyReferencesRestoreCurrentObjectComponentAndSystemInstancesAfterReplacement()
    {
        var scene = new GameScene("Property references");
        SceneManager.LoadScene(scene);
        GameObject owner = scene.CreateObject("Owner");
        GameObject target = scene.CreateObject("Target");
        ReferenceComponent component = target.AddComponent<ReferenceComponent>();
        StateSystem system = scene.AddSystem<StateSystem>();
        PropertyReferenceProbe probe = owner.AddComponent<PropertyReferenceProbe>();
        probe.targetObject = target;
        probe.targetComponent = component;
        probe.targetSystem = system;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        byte[] properties = m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets);
        byte[] graph = m_serialization.Serialize(scene, m_serializationContext);
        Assert.True(SceneManager.UnloadScene(scene));
        GameScene replacement = m_serialization.Deserialize<GameScene>(graph, m_serializationContext);
        SceneManager.LoadScene(replacement);
        PropertyReferenceProbe restored = replacement.GetObjects()
            .Single(value => value.name == "Owner")
            .GetComponents()
            .OfType<PropertyReferenceProbe>()
            .Single();
        GameObject current = replacement.GetObjects().Single(value => value.name == "Target");
        restored.targetObject = null;
        restored.targetComponent = null;
        restored.targetSystem = null;
        _ = m_scenePropertySerialization.RestoreProperties(restored, properties, m_serialization, assets);
        Assert.Same(current, restored.targetObject);
        Assert.Same(current.GetComponents().OfType<ReferenceComponent>().Single(), restored.targetComponent);
        Assert.Same(replacement.GetSystems().OfType<StateSystem>().Single(), restored.targetSystem);
        Assert.Equal(target.identity.persistentID, current.identity.persistentID);
        Assert.NotSame(target, current);
        Assert.True(target.isDestroyed);
    }

    [Fact]
    public void PropertyReferencesRejectForeignScenesAndIdentityDomains()
    {
        var scene = new GameScene("Owner");
        PropertyReferenceProbe probe = scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>();
        var other = new GameScene("Other");
        probe.targetObject = other.CreateObject("Foreign scene");
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        Assert.ThrowsAny<Exception>(() => m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets));
        var identities = new IdentityAllocator();
        using var world = new SceneWorld(identities, m_types);
        using (world.EnterScope())
        {
            var foreign = new GameScene("Foreign domain");
            probe.targetObject = foreign.CreateObject("Foreign domain");
        }
        Assert.ThrowsAny<Exception>(() => m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets));
        probe.targetObject = null;
        Assert.NotEmpty(m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets));
    }

    [Fact]
    public void MissingPropertyTargetRejectsRestoreWithoutAssigningTheDestroyedObject()
    {
        var scene = new GameScene("Missing property target");
        PropertyReferenceProbe probe = scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>();
        GameObject target = scene.CreateObject("Target");
        probe.targetObject = target;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        byte[] property = m_scenePropertySerialization.CaptureProperty(
            probe,
            nameof(PropertyReferenceProbe.targetObject),
            m_serialization,
            assets
        );
        scene.DestroyObject(target);
        probe.targetObject = null;
        Assert.ThrowsAny<Exception>(() => m_scenePropertySerialization.RestoreProperties(probe, property, m_serialization, assets));
        Assert.Null(probe.targetObject);
        probe.targetObject = target;
        Assert.ThrowsAny<Exception>(() => m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets));
        probe.targetObject = null;
    }

    [Fact]
    public void NestedPropertyReadsAndGetterFailuresRestoreTheOuterReferenceScope()
    {
        var scene = new GameScene("Outer");
        PropertyReferenceProbe probe = scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>();
        probe.targetObject = scene.CreateObject("Outer target");
        var nestedScene = new GameScene("Nested");
        ReferenceComponent nested = nestedScene.CreateObject("Nested owner").AddComponent<ReferenceComponent>();
        nested.targetObject = nestedScene.CreateObject("Nested target");
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        probe.beforeRead = () =>
        {
            byte[] value = m_scenePropertySerialization.CaptureProperty(
                nested,
                nameof(ReferenceComponent.targetObject),
                m_serialization,
                assets
            );
            nested.targetObject = null;
            _ = m_scenePropertySerialization.RestoreProperties(nested, value, m_serialization, assets);
            Assert.NotNull(nested.targetObject);
        };
        byte[] properties = m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets);
        GameObject original = Assert.IsType<GameObject>(probe.targetObject);
        probe.targetObject = null;
        _ = m_scenePropertySerialization.RestoreProperties(probe, properties, m_serialization, assets);
        Assert.Same(original, probe.targetObject);
        probe.beforeRead = () => throw new InvalidOperationException("Expected property getter failure.");
        Assert.ThrowsAny<Exception>(() => m_scenePropertySerialization.CaptureProperties(probe, m_serialization, assets));
        probe.beforeRead = null;
        // A leaked property scope would treat this independent prefab root as an out-of-bound reference.
        Assert.NotEmpty(m_serialization.Serialize(nestedScene.CreateObject("Independent prefab"), m_serializationContext));
    }

    private sealed class SceneAssetResolver(
        AssetObject asset,
        Guid stableTypeID
    ) : IAssetReferenceResolver
    {
        public AssetObject Resolve(
            Guid persistentID,
            Guid typeID,
            string lastKnownPath,
            Type expectedType,
            string propertyPath
        ) {
            Assert.Equal(asset.identity.persistentID, persistentID);
            Assert.Equal(stableTypeID, typeID);
            Assert.IsAssignableFrom(expectedType, asset);
            return asset;
        }
    }
}
