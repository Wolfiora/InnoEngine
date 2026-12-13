using Xunit;
using Inno.Assets;

namespace Inno.Scene.Tests;

public sealed partial class EngineAssetIntegrationTests
{
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    [Fact]
    public void PropertyReferenceScopePreservesTheCanonicalAssetResolver()
    {
        WriteAsset("Text/property-reference.txt", "property source");
        Assert.True(m_assets.Import(new AssetPath(new AssetSourceID(), "Text/property-reference.txt")));
        TextAsset asset = m_assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "Text/property-reference.txt"));
        var scene = new GameScene("Asset property reference");
        EngineAssetReferenceComponent component = scene.CreateObject("Owner").AddComponent<EngineAssetReferenceComponent>();
        component.asset = asset;
        byte[] state = m_scenePropertySerialization.CaptureProperties(component, m_fixture.serialization, m_assets);
        component.asset = null;
        _ = m_scenePropertySerialization.RestoreProperties(component, state, m_fixture.serialization, m_assets);
        Assert.Same(asset, component.asset);
        DestroyScene(scene);
    }
}
