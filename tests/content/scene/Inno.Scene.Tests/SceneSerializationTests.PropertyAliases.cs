using System;
using System.Linq;
using Xunit;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Scene.Tests;

public sealed partial class SceneSerializationTests
{
    private readonly SceneElementSerialization m_sceneElementSerialization = new();
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    [Fact]
    public void ElementPropertyAliasesResolveThroughTheCurrentSceneIdentityOwner()
    {
        var scene = new GameScene("Property aliases");
        PropertyReferenceProbe probe = scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>();
        GameObject original = scene.CreateObject("Original");
        GameObject replacement = scene.CreateObject("Replacement");
        probe.targetObject = original;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        byte[] source = m_sceneElementSerialization.CaptureState(probe, m_serialization, assets);
        // The fixture uses the ordinary serializer and verifies its complete current envelope before mutation.
        PropertyElementEnvelope envelope = m_serialization.Deserialize<PropertyElementEnvelope>(source, m_serializationContext);
        Assert.Equal(m_types.GetTypeRef(typeof(PropertyReferenceProbe)).stableID, envelope.typeId);
        probe.targetObject = null;
        m_sceneElementSerialization.RestoreState(
            probe,
            m_serialization.Serialize(envelope, m_serializationContext),
            m_serialization,
            assets
        );
        Assert.Same(original, probe.targetObject);
        envelope.aliasIds = [original.identity.persistentID];
        envelope.aliasTargets = [replacement.identity.persistentID];
        scene.DestroyObject(original);
        probe.targetObject = null;
        m_sceneElementSerialization.RestoreState(
            probe,
            m_serialization.Serialize(envelope, m_serializationContext),
            m_serialization,
            assets
        );
        Assert.Same(replacement, probe.targetObject);
        Assert.NotSame(original, probe.targetObject);
    }

    [Fact]
    public void ElementPropertyAliasesRejectCollisionsMissingTargetsAndMalformedMetadata()
    {
        var scene = new GameScene("Invalid property aliases");
        PropertyReferenceProbe probe = scene.CreateObject("Owner").AddComponent<PropertyReferenceProbe>();
        GameObject original = scene.CreateObject("Original");
        GameObject replacement = scene.CreateObject("Replacement");
        probe.targetObject = original;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        PropertyElementEnvelope envelope = m_serialization.Deserialize<PropertyElementEnvelope>(
            m_sceneElementSerialization.CaptureState(probe, m_serialization, assets),
            m_serializationContext
        );
        envelope.aliasIds = [original.identity.persistentID];
        envelope.aliasTargets = [replacement.identity.persistentID];
        probe.targetObject = null;
        Exception collision = Assert.ThrowsAny<Exception>(Restore);
        Assert.Contains("Duplicate scene graph local identity", collision.ToString());
        Assert.Null(probe.targetObject);
        envelope.aliasIds = [Guid.NewGuid()];
        envelope.aliasTargets = [Guid.NewGuid()];
        Exception missing = Assert.ThrowsAny<Exception>(Restore);
        Assert.Contains("targets missing object", missing.ToString());
        Assert.Null(probe.targetObject);
        envelope.aliasIds = [Guid.Empty];
        envelope.aliasTargets = [replacement.identity.persistentID];
        Exception malformed = Assert.ThrowsAny<Exception>(Restore);
        Assert.Contains("invalid type, dependency or alias metadata", malformed.ToString());
        Assert.Null(probe.targetObject);

        void Restore()
            => m_sceneElementSerialization.RestoreState(
                probe,
                m_serialization.Serialize(envelope, m_serializationContext),
                m_serialization,
                assets
            );
    }

    [Fact]
    public void ElementPropertyRestoreRejectsReferencesOfTheWrongCurrentComponentType()
    {
        var scene = new GameScene("Wrong property reference type");
        GameObject owner = scene.CreateObject("Owner");
        PropertyReferenceProbe probe = owner.AddComponent<PropertyReferenceProbe>();
        ReferenceComponent target = owner.AddComponent<ReferenceComponent>();
        probe.targetComponent = probe;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        PropertyElementEnvelope envelope = m_serialization.Deserialize<PropertyElementEnvelope>(
            m_sceneElementSerialization.CaptureState(target, m_serialization, assets),
            m_serializationContext
        );
        envelope.properties = m_scenePropertySerialization.CaptureProperty(
            probe,
            nameof(PropertyReferenceProbe.targetComponent),
            m_serialization,
            assets
        );
        Exception failure = Assert.ThrowsAny<Exception>(() => m_sceneElementSerialization.RestoreState(
            target,
            m_serialization.Serialize(envelope, m_serializationContext),
            m_serialization,
            assets
        ));
        Assert.Contains("targetComponent", failure.ToString());
        Assert.Null(target.targetComponent);
    }

    [Fact]
    public void PropertyRestoreRejectsAnInvalidReferenceKindBeforeAssigningTheTarget()
    {
        var scene = new GameScene("Invalid reference kind");
        GameObject owner = scene.CreateObject("Owner");
        PropertyReferenceProbe probe = owner.AddComponent<PropertyReferenceProbe>();
        probe.targetComponent = owner.transform;
        IAssetReferenceResolver assets = m_serializationContext.GetRequired<IAssetReferenceResolver>();
        SerializationPropertySnapshot property = m_scenePropertySerialization.CapturePropertySnapshots(probe, m_serialization, assets)
            .Single(value => value.name == nameof(PropertyReferenceProbe.targetComponent));
        byte[] original = property.data.ToArray();
        PropertyReferenceTokenFixture token = m_serialization.Deserialize<PropertyReferenceTokenFixture>(original, m_serializationContext);
        Assert.Equal(owner.transform.identity.persistentID, token.sourceId);
        token.kind = int.MaxValue;
        byte[] invalid = m_serialization.Serialize(token, m_serializationContext);
        Assert.Equal(original.Length, invalid.Length);
        byte[] payload = m_scenePropertySerialization.CaptureProperty(
            probe,
            nameof(PropertyReferenceProbe.targetComponent),
            m_serialization,
            assets
        );
        int offset = payload.AsSpan().IndexOf(original);
        Assert.True(offset >= 0, "The public property document did not contain its independently encoded value.");
        invalid.CopyTo(payload.AsSpan(offset, invalid.Length));
        probe.targetComponent = null;
        Exception failure = Assert.ThrowsAny<Exception>(
            () => m_scenePropertySerialization.RestoreProperties(probe, payload, m_serialization, assets)
        );
        Assert.Contains("not a GameComponent reference", failure.ToString());
        Assert.Null(probe.targetComponent);
    }
}
