using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Scene.Tests;

[Collection(nameof(SceneTestsCollection))]
public sealed class PluginSceneReloadTests : IDisposable
{
    private static readonly Guid COMPONENT_TYPE_ID = Guid.Parse("9f67d41e-082b-46d5-aaf0-dfc76c693182");

    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SceneWorld m_world;
    private readonly SceneReloadService m_reload;
    private readonly SerializationRegistry m_serialization;
    private readonly IAssetReferenceResolver m_assets;
    private readonly SerializationContext m_serializationContext;
    private readonly IDisposable m_sceneScope;
    private readonly string m_artifactRoot;
    private AssemblyModuleHandle? m_activeModule;
    private IReadOnlyList<ReferenceRecoveryChange> m_changes = [];

    public PluginSceneReloadTests(SceneTestsFixture fixture)
    {
        m_modules = fixture.modules;
        m_artifactRoot = Path.Combine(Path.GetTempPath(), "InnoScenePluginModules", Guid.NewGuid().ToString("N"));
        m_types = fixture.types;
        m_world = fixture.world;
        m_reload = new SceneReloadService(fixture.world, fixture.serialization, fixture.assets);
        m_serialization = fixture.serialization;
        m_assets = fixture.assets;
        m_serializationContext = fixture.serializationContext;
        m_sceneScope = fixture.world.EnterScope();
    }

    public void Dispose()
    {
        m_world.UnloadAllScenes();
        if (m_activeModule is AssemblyModuleHandle activeModule)
        {
            _ = m_modules.Unload(activeModule);
        }
        m_sceneScope.Dispose();
        m_modules.generations.Wait();
        if (Directory.Exists(m_artifactRoot))
        {
            Directory.Delete(m_artifactRoot, recursive: true);
        }
    }

    [Fact]
    public void DuplicatingASubtreeKeepsItsMissingComponentUnderANewIdentity()
    {
        m_activeModule = m_modules.Load(CreateRequest());
        GameScene scene = m_world.LoadNewScene("Plugin Duplicate");
        GameObject owner = scene.CreateObject("Plugin Owner");
        (Guid componentPersistentID, string typeName) = AttachPluginComponent(owner);
        RemovePlugin();
        m_modules.generations.Wait();
        m_activeModule = null;

        GameObject duplicate = new SceneSubtreeSerialization().Duplicate(owner, m_serialization, m_assets);

        Assert.NotSame(owner, duplicate);
        Assert.NotEqual(owner.identity.persistentID, duplicate.identity.persistentID);
        MissingGameBehavior missing = Assert.IsType<MissingGameBehavior>(
            duplicate.GetComponents().Single(component => component is not Transform)
        );
        Assert.NotEqual(componentPersistentID, missing.identity.persistentID);
        Assert.Equal(typeName, missing.missingTypeName);
        Assert.Equal(
            componentPersistentID,
            owner.GetComponents().Single(component => component is not Transform).identity.persistentID
        );

        byte[] saved = m_serialization.Serialize(scene, m_serializationContext);
        m_world.UnloadAllScenes();
        GameScene reopened = m_serialization.Deserialize<GameScene>(saved, m_serializationContext);
        Assert.Equal(2, reopened.GetObjects().Count());
    }

    [Fact]
    public void RemovingAndRestoringAPluginGenerationPreservesItsComponentAsMissingState()
    {
        m_activeModule = m_modules.Load(CreateRequest());
        GameScene scene = m_world.LoadNewScene("Plugin Reload");
        GameObject owner = scene.CreateObject("Plugin Owner");
        (Guid componentPersistentID, string typeName) = AttachPluginComponent(owner);
        RemovePlugin();
        m_modules.generations.Wait();
        m_activeModule = null;

        MissingGameBehavior missing = Assert.IsType<MissingGameBehavior>(
            owner.GetComponents().Single(component => component is not Transform)
        );
        Assert.Equal(componentPersistentID, missing.identity.persistentID);
        Assert.Equal(COMPONENT_TYPE_ID, missing.missingType.stableID);
        Assert.Equal(typeName, missing.missingTypeName);
        Assert.False(missing.missingType.IsValid(m_types));
        ReferenceRecoveryChange missingChange = Assert.Single(
            m_changes.Where(change => (change.missingState.descriptor.targetPersistentID == componentPersistentID))
        );
        Assert.Equal(ReferenceResolutionState.Missing, missingChange.resolution.state);
        Assert.Equal(COMPONENT_TYPE_ID, missingChange.missingState.descriptor.expectedStableTypeID);
        Assert.False(missingChange.missingState.payload.IsEmpty);

        using (AssemblyReloadSession recovery = m_modules.BeginReload([CreateRequest()]))
        {
            m_activeModule = recovery.context.module;
            ISceneReloadStateTransfer transfer = m_reload.Capture(
                recovery.context.GetContext<TypeCacheReloadContext>()
            );
            transfer.PrepareForActivation();
            recovery.Activate();
            transfer.Apply();
            _ = recovery.Complete();
            transfer.Complete();
            m_changes = transfer.recoveryChanges;
            Assert.Empty(transfer.retiredObjects);
        }

        GameBehavior recovered = owner.GetComponents().Single(component => component is not Transform);
        Assert.IsNotType<MissingGameBehavior>(recovered);
        Assert.Equal(COMPONENT_TYPE_ID, m_types.GetTypeRef(recovered.GetType()).stableID);
        Assert.Equal(componentPersistentID, recovered.identity.persistentID);
        Assert.Equal(47, GetValue(recovered));
        ReferenceRecoveryChange recoveredChange = Assert.Single(
            m_changes.Where(change => (change.missingState.descriptor.targetPersistentID == componentPersistentID))
        );
        Assert.Equal(ReferenceResolutionState.Resolved, recoveredChange.resolution.state);
        Assert.Equal(recovered.identity.runtimeIdentity, recoveredChange.resolution.runtimeIdentity);
    }

    [Fact]
    public void ForeignAllocatorFailsBeforeReplacingAnEditComponentAndRollbackRestoresItsState()
    {
        m_activeModule = m_modules.Load(CreateRequest());
        GameScene scene = m_world.LoadNewScene("Owned Edit Scene");
        GameObject owner = scene.CreateObject("Owned Component");
        _ = AttachPluginComponent(owner);
        GameBehavior previous = owner.GetComponents().Single(component => component is not Transform);
        Identity previousIdentity = previous.identity;
        using AssemblyReloadSession removal = m_modules.BeginReload([], [CreateRequest().moduleName]);
        ISceneReloadStateTransfer transfer = m_reload.Capture(removal.context.GetContext<TypeCacheReloadContext>());
        transfer.PrepareForActivation();
        removal.Activate();
        using (new IdentityAllocator().EnterScope())
        {
            Exception failure = Assert.ThrowsAny<Exception>(() => transfer.Apply());
            Assert.Contains("domain", failure.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Same(previous, owner.GetComponents().Single(component => component is not Transform));
            Assert.Equal(previousIdentity, previous.identity);
        }
        transfer.RollbackStructure();
        removal.Rollback();
        transfer.RestorePreviousState();
        Assert.Same(previous, owner.GetComponents().Single(component => component is not Transform));
        Assert.Equal(previousIdentity, previous.identity);
        Assert.Equal(47, GetValue(previous));
    }

    private DotNetModuleSource CreateRequest()
        => new()
    {
        moduleName = "SceneReloadPluginTests",
        artifactRootDirectory = m_artifactRoot,
        mainAssemblyPath = Path.Combine(
            AppContext.BaseDirectory,
            "Modules",
            "SceneReload",
            "Inno.Scene.Reload.TestModule.dll"
        ),
        domain = AssemblyDomain.InnoPlugin,
        scope = AssemblyScope.Runtime
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private (Guid, string) AttachPluginComponent(GameObject owner)
    {
        Type type = new TypeRef(COMPONENT_TYPE_ID).Resolve(m_types);
        GameBehavior original = owner.AddComponent(type);
        SetValue(original, 47);
        return (original.identity.persistentID, type.FullName!);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RemovePlugin()
    {
        using AssemblyReloadSession removal = m_modules.BeginReload([], [CreateRequest().moduleName]);
        ISceneReloadStateTransfer transfer = m_reload.Capture(removal.context.GetContext<TypeCacheReloadContext>());
        transfer.PrepareForActivation();
        removal.Activate();
        transfer.Apply();
        _ = removal.Complete();
        transfer.Complete();
        m_changes = transfer.recoveryChanges;
    }

    private static int GetValue(GameBehavior component) => (int)GetValueProperty(component).GetValue(component)!;

    private static void SetValue(
        GameBehavior component,
        int value
    ) => GetValueProperty(component).SetValue(component, value);

    private static PropertyInfo GetValueProperty(GameBehavior component)
        => component.GetType().GetProperty("value", BindingFlags.Instance | BindingFlags.Public)
           ?? throw new InvalidOperationException(
               $"Reload test component '{component.GetType().FullName}' does not expose its public state contract."
           );
}
