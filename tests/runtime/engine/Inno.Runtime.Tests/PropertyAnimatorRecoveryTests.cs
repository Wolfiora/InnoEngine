using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Animation;
using Inno.Animation.Assets;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Catalogs;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Runtime.Tests;

public sealed class PropertyAnimatorRecoveryTests
{
    private const string LEGACY_TYPE_ID = "a63fea47-1abc-43c7-89a9-76ab8872adbc";

    [Fact]
    public void LegacySceneAndPrefabKeepMissingBytesReferencesAndOverrides()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoPropertyAnimatorFixture", Guid.NewGuid().ToString("N"));
        string assetRoot = Path.Combine(root, "Assets");
        Directory.CreateDirectory(assetRoot);
        AssetPath scenePath = AssetPath.Project("Legacy.iscene");
        AssetPath prefabPath = AssetPath.Project("Legacy.iprefab");
        AssetPath sourcePath = AssetPath.Project("Source.ianimation");
        AssetPath overridePath = AssetPath.Project("Override.ianimation");
        Guid componentID;
        Guid transformID;
        Guid overrideID;
        try
        {
            using (EngineHost host = CreateHost(includeLegacyType: true))
            using (RuntimeSession session = host.CreateSession(new RuntimeSessionOptions()))
            using (AssetPipeline assets = CreateAssets(host, assetRoot, Path.Combine(root, "Before")))
            using (session.EnterExecutionScope())
            {
                AnimationAsset sourceController = CreateController();
                AnimationAsset overrideController = CreateController();
                Assert.True(assets.Save(sourcePath, sourceController));
                Assert.True(assets.Save(overridePath, overrideController));
                overrideID = overrideController.identity.persistentID;

                GameObject source = SceneManager.LoadNewScene("Prefab source").CreateObject("Source");
                PropertyAnimatorFixture original = source.AddComponent<PropertyAnimatorFixture>();
                original.controller = sourceController;
                source.AddComponent<ComponentLink>().target = original;
                PrefabAsset prefab = PrefabAsset.Capture(source, host.serialization, assets);
                Assert.True(assets.Save(prefabPath, prefab));

                GameScene scene = SceneManager.LoadNewScene("With override");
                GameObject instance = prefab.Instantiate(scene, host.serialization, assets);
                PropertyAnimatorFixture animator = instance.GetComponent<PropertyAnimatorFixture>()!;
                animator.controller = overrideController;
                animator.enabled = false;
                componentID = animator.identity.persistentID;
                transformID = instance.transform.identity.persistentID;
                Assert.True(assets.Save(scenePath, SceneAsset.Capture(scene, host.serialization, assets)));
            }

            using (EngineHost host = CreateHost(includeLegacyType: false))
            using (RuntimeSession session = host.CreateSession(new RuntimeSessionOptions()))
            using (AssetPipeline assets = CreateAssets(host, assetRoot, Path.Combine(root, "After")))
            using (session.EnterExecutionScope())
            {
                Assert.False(host.types.TryResolve(new TypeRef(new Guid(LEGACY_TYPE_ID)), out _));
                SceneAsset asset = assets.Load<SceneAsset>(scenePath);
                GameScene scene = asset.Restore(host.serialization, assets);
                GameObject owner = Assert.Single(scene.GetObjects());
                MissingGameComponent first = AssertMissing(owner);
                byte[] originalBytes = first.CaptureSerializedState();
                Assert.NotEmpty(originalBytes);
                Assert.Equal(componentID, first.identity.persistentID);
                Assert.Equal(transformID, owner.transform.identity.persistentID);
                Assert.Equal(2, owner.prefabInstance!.orphanedOverrideCount);
                var properties = new PropertyAnimatorFixture();
                host.serialization.RestorePropertiesData(
                    properties,
                    originalBytes,
                    context: new AssetSerializationContext().Create(assets)
                );
                Assert.False(properties.enabled);
                Assert.Equal(overrideID, properties.controller!.identity.persistentID);

                SceneAsset capture = SceneAsset.Capture(scene, host.serialization, assets);
                GameScene clone = capture.Instantiate(host.serialization, assets);
                GameObject clonedOwner = Assert.Single(clone.GetObjects());
                MissingGameComponent cloned = AssertMissing(clonedOwner);
                Assert.NotEqual(componentID, cloned.identity.persistentID);
                Assert.Equal(2, clonedOwner.prefabInstance!.orphanedOverrideCount);
                Assert.Equal(originalBytes, cloned.CaptureSerializedState());
                Assert.True(assets.Save(scenePath, capture));
            }

            using (EngineHost host = CreateHost(includeLegacyType: true))
            using (RuntimeSession session = host.CreateSession(new RuntimeSessionOptions()))
            using (AssetPipeline assets = CreateAssets(host, assetRoot, Path.Combine(root, "Recovered")))
            using (session.EnterExecutionScope())
            {
                GameScene scene = assets.Load<SceneAsset>(scenePath).Restore(host.serialization, assets);
                GameObject owner = Assert.Single(scene.GetObjects());
                PropertyAnimatorFixture restored = Assert.Single(owner.GetComponents().OfType<PropertyAnimatorFixture>());
                Assert.Equal(componentID, restored.identity.persistentID);
                Assert.Equal(transformID, owner.transform.identity.persistentID);
                Assert.Same(restored, owner.GetComponent<ComponentLink>()!.target);
                Assert.False(restored.enabled);
                Assert.Equal(overrideID, restored.controller!.identity.persistentID);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static MissingGameComponent AssertMissing(GameObject owner)
    {
        MissingGameComponent component = Assert.Single(owner.GetComponents().OfType<MissingGameComponent>());
        Assert.Equal(new Guid(LEGACY_TYPE_ID), component.missingType.stableID);
        Assert.Same(component, owner.GetComponent<ComponentLink>()!.target);
        return component;
    }

    private static AnimationAsset CreateController()
    {
        var motion = new AnimationMotion();
        var state = new AnimationState { motionID = motion.id };
        return new AnimationAsset { defaultState = state.id, states = [state], motions = [motion] };
    }

    private static EngineHost CreateHost(bool includeLegacyType)
    {
        Assembly fixtures = typeof(PropertyAnimatorRecoveryTests).Assembly;
        using var hostClosure = new DotNetAssemblyCatalogSource(typeof(AnimationClipImporter).Assembly, fixtures);
        return new EngineHostBuilder()
            .UseMetadataSources(
                new StaticAssemblyCatalogSource([..hostClosure.GetAssemblies(), fixtures], [typeof(object).Assembly]),
                new PropertyAnimatorCatalogSource(includeLegacyType),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
    }

    private static AssetPipeline CreateAssets(
        EngineHost host,
        string assetRoot,
        string library
    ) => new(
        host.modules,
        host.types,
        host.serialization,
        new IdentityAllocator(),
        host.diagnostics,
        host.logs,
        AssetPipelineOptions.Create(assetRoot, library) with { enableFileSystemWatcher = false }
    );

    [StableTypeID(LEGACY_TYPE_ID)]
    private sealed class PropertyAnimatorFixture : GameBehavior
    {
        [SerializableProperty]
        public AnimationAsset? controller { get; set; }
    }

    [StableTypeID("f4937af5-e0cb-4eb7-a72f-5449595cc873")]
    private sealed class ComponentLink : GameComponent
    {
        [SerializableProperty]
        public GameComponent? target { get; set; }
    }

    private sealed class PropertyAnimatorCatalogSource(bool includeLegacyType) : ITypeCatalogSource
    {
        private readonly ReflectionTypeCatalogSource m_source = new();

        public IReadOnlyList<Type> GetTypes(Assembly assembly)
            => includeLegacyType
               ? m_source.GetTypes(assembly)
               : m_source.GetTypes(assembly).Where(static type => type != typeof(PropertyAnimatorFixture)).ToArray();

        public TypeCatalogMetadata GetMetadata(Type type) => m_source.GetMetadata(type);

        public Type? ConstructGenericType(
            Type definition,
            IReadOnlyList<Type> arguments
        ) => m_source.ConstructGenericType(definition, arguments);

        public bool CanCreateInstance(Type type) => m_source.CanCreateInstance(type);

        public object CreateInstance(Type type) => m_source.CreateInstance(type);
    }
}
