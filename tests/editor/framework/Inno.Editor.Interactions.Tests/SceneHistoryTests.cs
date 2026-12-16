using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Mathematics;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scene.Layers;

namespace Inno.Editor.Interactions.Tests;

public sealed partial class SceneHistoryTests : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly SceneElementSerialization m_sceneElementSerialization = new();
    private readonly SceneSubtreeSerialization m_sceneSubtreeSerialization = new();
    private readonly string m_projectRoot = Path.Combine(Path.GetTempPath(), "InnoSceneHistoryTests", Guid.NewGuid().ToString("N"));
    private readonly EngineHost m_host;
    private readonly RuntimeSession m_session;
    private readonly IDisposable m_executionScope;
    private readonly AssetPipeline m_assets;
    private readonly ProjectSettingsStore m_settings;
    private readonly EditorInteractionRuntime m_runtime;
    private readonly SceneEdits m_edits;
    private readonly EditorReloadCoordinator m_reloads = new();

    public SceneHistoryTests()
    {
        Directory.CreateDirectory(Path.Combine(m_projectRoot, "Assets"));
        m_host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(SceneHistoryTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        m_session = m_host.CreateSession(
            new RuntimeSessionOptions
            {
                kind = RuntimeSessionKind.Edit,
                applicationID = "inno.tests.scene-history",
                createLogSink = _ => new FileLogSink(
                    Path.Combine(Path.Combine(m_projectRoot, "Library", "PersistentData", "inno.tests.scene-history"), "Logs")
                ),
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread
            }
        );
        m_executionScope = m_session.EnterExecutionScope();
        m_assets = new AssetPipeline(
            m_host.modules,
            m_host.types,
            m_host.serialization,
            new IdentityAllocator(),
            m_host.diagnostics,
            m_host.logs,
            AssetPipelineOptions.Create(
                Path.Combine(m_projectRoot, "Assets"),
                Path.Combine(m_projectRoot, "Library")
            )with { enableFileSystemWatcher = false }
        );
        m_settings = new ProjectSettingsStore(
            new FileByteDocumentStore(Path.Combine(m_projectRoot, "Settings.Project.inno")),
            m_host.types,
            m_host.serialization,
            new ProjectID("tests.scene-history"),
            m_assetSerializationContext.Create(m_assets)
        );
        m_runtime = OpenProject();
        m_edits = GetModule<SceneEdits>(m_runtime);
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_settings.Dispose();
        m_assets.Dispose();
        m_executionScope.Dispose();
        m_session.Dispose();
        m_host.Dispose();
        if (Directory.Exists(m_projectRoot))
        {
            Directory.Delete(m_projectRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CancellingTransformGesturePreservesNewerPositionUntilRetry()
    {
        Transform transform = CreateScene().CreateObject("Object").transform;
        using var gesture = new EditorEditGesture(m_runtime.interactions, "Move Object");
        Assert.True((await SetPropertyAsync(transform, "localPosition", """{"x":9,"y":2,"z":3}""")).succeeded);
        Vector3 preview = transform.localPosition;
        var newer = new Vector3(7, 8, 9);
        transform.localPosition = newer;
        Assert.False(gesture.Cancel().succeeded);
        Assert.Equal(newer, transform.localPosition);
        Assert.True(gesture.isActive);
        transform.localPosition = preview;
        Assert.True(gesture.Cancel().succeeded);
        Assert.Equal(Vector3.ZERO, transform.localPosition);
        Assert.False(m_runtime.interactions.history.canUndo);
    }

    [Fact]
    public async Task PropertyUndoRestoresOnlyThePropertyOnTheExistingSceneGraph()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Object");
        HistoryComponent component = gameObject.AddComponent<HistoryComponent>();
        component.value = 10;
        Guid sceneID = scene.identity.persistentID;
        Guid objectID = gameObject.identity.persistentID;
        Guid componentID = component.identity.persistentID;
        Assert.True((await SetPropertyAsync(component, nameof(HistoryComponent.value), "25")).succeeded);
        Assert.Equal(25, component.value);
        EditorHistoryResult undo = m_runtime.interactions.history.Undo();
        Assert.True(undo.succeeded, undo.message);
        Assert.Equal(10, component.value);
        Assert.Same(scene, IdentityAllocator.current.Get<GameScene>(sceneID));
        Assert.Same(gameObject, IdentityAllocator.current.Get<GameObject>(objectID));
        Assert.Same(component, IdentityAllocator.current.Get<GameComponent>(componentID));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(25, component.value);
    }

    [Fact]
    public async Task PropertyUndoRestoresEverySiblingChangedByThePrimarySetter()
    {
        CoupledHistoryComponent component = CreateScene().CreateObject("Coupled").AddComponent<CoupledHistoryComponent>();
        Assert.True(component.primary);
        Assert.Equal(CoupledHistoryMode.Base, component.mode);
        Assert.True((await SetPropertyAsync(component, nameof(CoupledHistoryComponent.mode), "\"Overlay\"")).succeeded);
        Assert.Equal(CoupledHistoryMode.Overlay, component.mode);
        Assert.False(component.primary);
        EditorHistoryResult undo = m_runtime.interactions.history.Undo();
        Assert.True(undo.succeeded, undo.message);
        Assert.Equal(CoupledHistoryMode.Base, component.mode);
        Assert.True(component.primary);
        EditorHistoryResult redo = m_runtime.interactions.history.Redo();
        Assert.True(redo.succeeded, redo.message);
        Assert.Equal(CoupledHistoryMode.Overlay, component.mode);
        Assert.False(component.primary);
    }

    [Fact]
    public async Task TransformManipulationTransactionUndoesAllLocalValuesAtomically()
    {
        GameObject gameObject = CreateScene().CreateObject("Manipulated");
        Transform transform = gameObject.transform;
        var position = new Vector3(3f, -2f, 4f);
        Quaternion rotation = Quaternion.CreateFromYawPitchRoll(0.2f, 0.3f, 0.4f);
        var scale = new Vector3(2f, 3f, 4f);
        using (EditorHistoryTransaction transaction = m_runtime.interactions.history.BeginTransaction("Move GameObject"))
        {
            Assert.True(
                (await m_edits.SetTransformAsync(
                    Snapshot(transform),
                    new SceneTransformAssignment { position = position, rotation = rotation, scale = scale }
                )).succeeded
            );
            transaction.Commit();
        }

        Assert.Equal("Move GameObject", m_runtime.interactions.history.undoName);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(Vector3.ZERO, transform.localPosition);
        Assert.Equal(Quaternion.identity, transform.localRotation);
        Assert.Equal(Vector3.ONE, transform.localScale);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(position, transform.localPosition);
        Assert.Equal(rotation, transform.localRotation);
        Assert.Equal(scale, transform.localScale);
    }

    [Fact]
    public async Task WorldPositionEditRestoresLocalStorageAndWorldResultThroughHistory()
    {
        GameScene scene = CreateScene();
        Transform parent = scene.CreateObject("Parent").transform;
        parent.localPosition = new Vector3(3f, -2f, 4f);
        parent.localScale = new Vector3(2f, 3f, 4f);
        Transform child = scene.CreateObject("Child").transform;
        child.SetParent(parent);
        Vector3 beforeLocal = child.localPosition;
        Vector3 beforeWorld = child.worldPosition;
        var requestedWorld = new Vector3(11f, 7f, 20f);
        Assert.True(
            (await m_edits.SetTransformAsync(
                Snapshot(child),
                new SceneTransformAssignment { position = requestedWorld, worldSpace = true }
            )).succeeded
        );
        Vector3 afterLocal = child.localPosition;
        Assert.Equal(requestedWorld, child.worldPosition);
        Assert.NotEqual(beforeLocal, afterLocal);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(beforeLocal, child.localPosition);
        Assert.Equal(beforeWorld, child.worldPosition);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(afterLocal, child.localPosition);
        Assert.Equal(requestedWorld, child.worldPosition);
    }

    [Fact]
    public async Task ComponentAddRemoveResetAndOrderPreserveLogicalIdentity()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Object");
        HistoryComponent first = AddTrackedElement<HistoryComponent>(gameObject, SceneActionIDs.ADD_COMPONENT);
        Guid firstID = first.identity.persistentID;
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Null(IdentityAllocator.current.Get<GameComponent>(firstID));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        HistoryComponent restoredFirst = Assert.IsType<HistoryComponent>(IdentityAllocator.current.Get<GameComponent>(firstID));
        Assert.NotSame(first, restoredFirst);
        Assert.Equal(7, restoredFirst.value);
        HistoryComponent second = AddTrackedElement<HistoryComponent>(gameObject, SceneActionIDs.ADD_COMPONENT);
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(second))
        );
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.SetComponentIndexAsync(snapshot, 1)).status);
        Assert.Equal(SceneEditStatus.Conflict, (await m_edits.SetComponentIndexAsync(snapshot, 1)).status);
        Assert.Equal(1, gameObject.GetComponentIndex(second));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(2, gameObject.GetComponentIndex(second));
        restoredFirst.value = 99;
        SceneObjectSnapshot reset = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(restoredFirst))
        );
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.ResetComponentsAsync([reset])).status);
        Assert.Equal(SceneEditStatus.NoChange, (await m_edits.ResetComponentsAsync([reset])).status);
        Assert.Equal(7, restoredFirst.value);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(99, restoredFirst.value);
        Assert.Same(restoredFirst, IdentityAllocator.current.Get<GameComponent>(firstID));
        RemoveTrackedElement(restoredFirst, SceneActionIDs.REMOVE_COMPONENT);
        Assert.Null(IdentityAllocator.current.Get<GameComponent>(firstID));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        HistoryComponent restoredAgain = Assert.IsType<HistoryComponent>(IdentityAllocator.current.Get<GameComponent>(firstID));
        Assert.Equal(99, restoredAgain.value);
    }

    [Fact]
    public void RemovingComponentRestoresSerializedAssetReferences()
    {
        string sourcePath = Path.Combine(m_projectRoot, "Assets", "Text", "shared.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        File.WriteAllText(sourcePath, "shared");
        AssetPath assetPath = AssetPath.Project("Text/shared.txt");
        Assert.True(m_assets.Import(assetPath));
        TextAsset asset = m_assets.Load<TextAsset>(assetPath);
        GameObject owner = CreateScene().CreateObject("Audio Source Owner");
        HistoryAssetReferenceComponent component = owner.AddComponent<HistoryAssetReferenceComponent>();
        component.asset = asset;
        Guid componentID = component.identity.persistentID;
        RemoveTrackedElement(component, SceneActionIDs.REMOVE_COMPONENT);
        EditorHistoryResult undo = m_runtime.interactions.history.Undo();
        Assert.True(undo.succeeded, undo.message);
        HistoryAssetReferenceComponent restored = Assert.IsType<HistoryAssetReferenceComponent>(
            IdentityAllocator.current.Get<GameComponent>(componentID)
        );
        Assert.Same(asset, restored.asset);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(IdentityAllocator.current.Get<GameComponent>(componentID));
    }

    [Fact]
    public void UndoMissingPluginComponentRecoversItsAssetAndKeepsTheRedoBranch()
    {
        AssetPath path = AssetPath.Project("shared.txt");
        string sourcePath = Path.Combine(m_projectRoot, "Assets", "shared.txt");
        File.WriteAllText(sourcePath, "shared recovery content");
        m_assets.Import(path);
        TextAsset asset = m_assets.Load<TextAsset>(path);
        Guid assetID = asset.identity.persistentID;
        byte[] sourceIdentity = File.ReadAllBytes(sourcePath + ".imeta");
        ReloadHistoryModule(install: true);
        GameObject owner = CreateScene().CreateObject("Recovery Owner");
        Guid componentID = AddAndRemoveReloadableComponent(owner, asset, rejectRestore: false);
        File.Delete(sourcePath);
        m_assets.Rescan();
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
        EditorHistoryResult undo = m_runtime.interactions.history.Undo();
        Assert.True(undo.succeeded, undo.message);
        MissingGameComponent missing = Assert.IsType<MissingGameComponent>(m_session.scenes.Find<GameComponent>(componentID));
        int missingRuntimeID = Assert.IsType<int>(missing.identity.runtimeID);
        Assert.Equal(componentID, missing.identity.persistentID);
        File.WriteAllText(sourcePath, "shared recovery content");
        File.WriteAllBytes(sourcePath + ".imeta", sourceIdentity);
        m_assets.Rescan();
        ReloadHistoryModule(install: true);
        AssertRecoveredComponent(componentID, assetID, missingRuntimeID);
        EditorHistoryResult redo = m_runtime.interactions.history.Redo();
        Assert.True(redo.succeeded, redo.message);
        Assert.Null(m_session.scenes.Find<GameComponent>(componentID));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        AssertRecoveredComponent(componentID, assetID, missingRuntimeID);
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
    }

    [Fact]
    public void FailedMissingRecoveryPreservesPlaceholderAndHistoryForRetry()
    {
        ReloadHistoryModule(install: true);
        GameObject owner = CreateScene().CreateObject("Rejected Recovery");
        Guid componentID = AddAndRemoveReloadableComponent(owner, null, rejectRestore: true);
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        MissingGameComponent missing = Assert.IsType<MissingGameComponent>(m_session.scenes.Find<GameComponent>(componentID));
        AssertRejectedHistoryModule();
        m_host.modules.generations.Wait();
        Assert.Same(missing, m_session.scenes.Find<GameComponent>(componentID));
        Assert.False(missing.missingType.IsValid(m_host.types));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(m_session.scenes.Find<GameComponent>(componentID));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.IsType<MissingGameComponent>(m_session.scenes.Find<GameComponent>(componentID));
    }

    [Fact]
    public async Task MissingComponentEditsPreserveOriginalStateAndRecoveryDoesNotDirtySavedScene()
    {
        ReloadHistoryModule(install: true);
        GameScene scene = CreateScene();
        GameObject owner = scene.CreateObject("Editable Missing");
        Guid id = AddAndRemoveReloadableComponent(owner, null, rejectRestore: false);
        owner.AddComponent<HistoryComponent>();
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        MissingGameComponent missing = Assert.IsType<MissingGameComponent>(m_session.scenes.Find<GameComponent>(id));
        int initialIndex = owner.GetComponentIndex(missing);
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(missing))
        );
        SceneEdits edits = GetModule<SceneEdits>(m_runtime);
        Assert.Equal(SceneEditStatus.Applied, (await edits.SetComponentIndexAsync(snapshot, owner.GetComponents().Count - 1)).status);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(initialIndex, owner.GetComponentIndex(missing));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        RemoveTrackedElement(missing, SceneActionIDs.REMOVE_COMPONENT);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.IsType<MissingGameComponent>(m_session.scenes.Find<GameComponent>(id));
        IEditorSceneWorkspace documents = GetModule<IEditorSceneWorkspace>(m_runtime);
        documents.Save(scene, "Scenes");
        Assert.False(documents.IsDirty(scene));
        ReloadHistoryModule(install: true);
        AssertRecoveredValue(id);
        Assert.False(GetModule<IEditorSceneWorkspace>(m_runtime).IsDirty(scene));
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
        Assert.False(GetModule<IEditorSceneWorkspace>(m_runtime).IsDirty(scene));
    }

    [Fact]
    public void MissingSystemUndoAndRemovalKeepItsLogicalTypeForRecovery()
    {
        ReloadHistoryModule(install: true);
        GameScene scene = CreateScene();
        Guid id = AddAndRemoveReloadableSystem(scene);
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        MissingGameSystem missing = Assert.IsType<MissingGameSystem>(m_session.scenes.Find<GameSystem>(id));
        RemoveTrackedElement(missing, SceneActionIDs.REMOVE_SYSTEM);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        ReloadHistoryModule(install: true);
        AssertRecoveredSystem(id);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(m_session.scenes.Find<GameSystem>(id));
        ReloadHistoryModule(install: false);
        m_host.modules.generations.Wait();
    }

    [Fact]
    public void ExternalResolversAreRestoredBeforeDomainPropertyCompensation()
    {
        bool externalCandidateActive = false;
        var participant = new ExternalRecoveryOrder(() => externalCandidateActive);
        using IDisposable registration = m_reloads.Register(participant);
        using AssemblyReloadSession reload = m_host.modules.BeginReload([CreateHistoryRequest()]);
        Assert.Throws<InvalidOperationException>(
            () => m_reloads.Execute(
                reload,
                new ExternalContentChange(() => externalCandidateActive = true, () => externalCandidateActive = false)
            )
        );
        Assert.True(participant.restored);
        Assert.False(externalCandidateActive);
        reload.Dispose();
        m_host.modules.generations.Wait();
        Assert.Equal(GenerationState.Ready, m_host.modules.generations.state);
    }

    [Fact]
    public void RemovingAnElementAndSubtreeRestoresExternalSceneReferences()
    {
        GameScene scene = CreateScene();
        GameObject targetObject = scene.CreateObject("Target");
        GameObject targetChild = scene.CreateObject("Child");
        targetChild.transform.SetParent(targetObject.transform);
        HistoryComponent targetComponent = targetChild.AddComponent<HistoryComponent>();
        targetComponent.value = 41;
        GameObject referenceObject = scene.CreateObject("References");
        HistoryReferenceComponent references = referenceObject.AddComponent<HistoryReferenceComponent>();
        references.targetComponent = targetComponent;
        references.targetObject = targetChild;
        Guid componentID = targetComponent.identity.persistentID;
        Guid rootID = targetObject.identity.persistentID;
        Guid childID = targetChild.identity.persistentID;
        RemoveTrackedElement(targetComponent, SceneActionIDs.REMOVE_COMPONENT);
        EditorHistoryResult restoreComponentResult = m_runtime.interactions.history.Undo();
        Assert.True(restoreComponentResult.succeeded, restoreComponentResult.message);
        HistoryComponent restoredComponent = Assert.IsType<HistoryComponent>(IdentityAllocator.current.Get<GameComponent>(componentID));
        Assert.Same(restoredComponent, references.targetComponent);
        Assert.Equal(41, restoredComponent.value);
        Assert.True(
            m_runtime.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [EditorObjectReference.Capture(targetObject)])
            ).succeeded
        );
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        GameObject restoredRoot = Assert.IsType<GameObject>(IdentityAllocator.current.Get<GameObject>(rootID));
        GameObject restoredChild = Assert.IsType<GameObject>(IdentityAllocator.current.Get<GameObject>(childID));
        Assert.Same(restoredRoot.transform, restoredChild.transform.parent);
        Assert.Same(restoredChild, references.targetObject);
        Assert.Equal(componentID, references.targetComponent?.identity.persistentID);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Null(IdentityAllocator.current.Get<GameObject>(rootID));
    }

    [Fact]
    public void ElementRestoreRejectsAnotherLogicalTypesPayloadBeforeAttachingElements()
    {
        GameScene scene = CreateScene();
        GameObject sourceObject = scene.CreateObject("Source");
        HistoryReferenceComponent source = sourceObject.AddComponent<HistoryReferenceComponent>();
        byte[] incompatibleState = m_sceneElementSerialization.CaptureState(source, m_host.serialization, m_assets);
        GameObject owner = scene.CreateObject("Owner");
        TypeRef componentType = m_host.types.GetTypeRef(typeof(HistoryComponent));
        TypeRef systemType = m_host.types.GetTypeRef(typeof(HistorySystem));
        Guid componentID = Guid.NewGuid();
        Guid systemID = Guid.NewGuid();
        InvalidDataException componentFailure = Assert.Throws<InvalidDataException>(
            () => m_sceneElementSerialization.RestoreComponent(
                owner,
                componentType,
                componentID,
                componentIndex: owner.GetComponents().Count,
                incompatibleState,
                m_host.serialization,
                m_assets
            )
        );
        InvalidDataException systemFailure = Assert.Throws<InvalidDataException>(
            () => m_sceneElementSerialization.RestoreSystem(
                scene,
                systemType,
                systemID,
                systemIndex: scene.GetSystems().Count,
                incompatibleState,
                m_host.serialization,
                m_assets
            )
        );
        Assert.Contains("type", componentFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("type", systemFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(IdentityAllocator.current.Get<GameComponent>(componentID));
        Assert.Null(IdentityAllocator.current.Get<GameSystem>(systemID));
    }

    [Fact]
    public void ElementRestoreRemovesPartialElementWhenRestoreCallbackFails()
    {
        GameScene scene = CreateScene();
        GameObject sourceOwner = scene.CreateObject("Source");
        RestoreCleanupFailureComponent source = sourceOwner.AddComponent<RestoreCleanupFailureComponent>();
        byte[] state = m_sceneElementSerialization.CaptureState(source, m_host.serialization, m_assets);
        GameObject targetOwner = scene.CreateObject("Target");
        TypeRef typeRef = m_host.types.GetTypeRef(typeof(RestoreCleanupFailureComponent));
        Guid persistentID = Guid.NewGuid();
        _ = Assert.ThrowsAny<Exception>(
            () => m_sceneElementSerialization.RestoreComponent(
                targetOwner,
                typeRef,
                persistentID,
                componentIndex: targetOwner.GetComponents().Count,
                state,
                m_host.serialization,
                m_assets
            )
        );
        Assert.Null(IdentityAllocator.current.Get<GameComponent>(persistentID));
    }

    [Fact]
    public void FailedSubtreeRestoreRemovesEveryCreatedObjectDespiteDestructionCallbackFailures()
    {
        GameScene scene = CreateScene();
        GameObject retained = scene.CreateObject("Retained");
        GameObject root = scene.CreateObject("Root");
        GameObject child = scene.CreateObject("Child");
        child.transform.SetParent(root.transform);
        _ = child.AddComponent<SubtreeRestoreFailureComponent>();
        byte[] state = m_sceneSubtreeSerialization.Capture(root, m_host.serialization, m_assets);
        Guid rootID = root.identity.persistentID;
        Guid childID = child.identity.persistentID;
        Assert.True(scene.DestroyObject(root));
        SubtreeRestoreFailureComponent.throwOnDestroy = true;
        try
        {
            _ = Assert.ThrowsAny<Exception>(
                () => m_sceneSubtreeSerialization.Restore(scene, state, m_host.serialization, m_assets, parent: null, siblingIndex: 0)
            );
        }
        finally
        {
            SubtreeRestoreFailureComponent.throwOnDestroy = false;
        }

        Assert.Equal([retained], scene.GetObjects());
        Assert.Null(IdentityAllocator.current.Get<GameObject>(rootID));
        Assert.Null(IdentityAllocator.current.Get<GameObject>(childID));
    }

    [Fact]
    public void FailedSubtreeHistoryRestoreReportsPreservedOnlyAfterExactSceneRecovery()
    {
        GameScene scene = CreateScene();
        GameObject retained = scene.CreateObject("Retained");
        GameObject root = scene.CreateObject("Root");
        GameObject child = scene.CreateObject("Child");
        child.transform.SetParent(root.transform);
        _ = child.AddComponent<SubtreeRestoreFailureComponent>();
        Guid rootID = root.identity.persistentID;
        Guid childID = child.identity.persistentID;
        Assert.True(
            m_runtime.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [EditorObjectReference.Capture(root)])
            ).succeeded
        );
        SubtreeRestoreFailureComponent.throwOnDestroy = true;
        EditorHistoryResult result;
        try
        {
            result = m_runtime.interactions.history.Undo();
        }
        finally
        {
            SubtreeRestoreFailureComponent.throwOnDestroy = false;
        }

        Assert.False(result.succeeded);
        Assert.True(result.statePreserved, result.message);
        Assert.True(m_runtime.interactions.history.canUndo);
        Assert.Equal([retained], scene.GetObjects());
        Assert.Null(IdentityAllocator.current.Get<GameObject>(rootID));
        Assert.Null(IdentityAllocator.current.Get<GameObject>(childID));
    }

    [Fact]
    public void SceneMovesRejectForeignCatalogsAndSceneRootsAsSources()
    {
        GameScene source = CreateScene();
        GameScene destination = CreateScene();
        GameObject child = source.CreateObject("Child");
        EditorObjectReference target = Snapshot(destination).reference;
        EditorActionRequest Request(EditorObjectReference item)
            => m_runtime.interactions.CreateRequest(SceneActionIDs.MOVE_GAME_OBJECTS, new SceneObjectMove(), [item, target]);
        EditorActionRequest valid = Request(Snapshot(child).reference);
        Assert.True(m_runtime.interactions.Query(valid).canExecute);
        using EditorInteractionRuntime other = OpenProject();
        Assert.Equal(EditorActionStatus.Conflict, other.interactions.Query(valid).status);
        Assert.Equal(EditorActionStatus.Conflict, other.interactions.Execute(valid).status);
        EditorActionRequest invalid = Request(Snapshot(source).reference);
        Assert.False(m_runtime.interactions.Query(invalid).canExecute);
        Assert.False(m_runtime.interactions.Execute(invalid).succeeded);
        Assert.Same(source, child.scene);
        Assert.False(other.interactions.history.canUndo);
        Assert.False(m_runtime.interactions.history.canUndo);
    }

    [Fact]
    public void CrossSceneMoveRejectsSourceChangesAfterDragStarted()
    {
        GameScene source = CreateScene();
        GameScene destination = CreateScene();
        GameObject child = source.CreateObject("Child");
        GameObject first = destination.CreateObject("First");
        SceneObjectSnapshot captured = Snapshot(child);
        var move = new SceneObjectMove
        {
            expectedHierarchyRevision = Snapshot(destination).hierarchyRevision,
            expectedSources = [new SceneMoveSource
            {
                sceneID = captured.scene.persistentID,
                hierarchyRevision = captured.hierarchyRevision
            }]
        };
        EditorActionRequest Request()
            => m_runtime.interactions.CreateRequest(
                SceneActionIDs.MOVE_GAME_OBJECTS,
                move,
                [captured.reference, EditorObjectReference.Capture(destination)]
            );
        EditorActionRequest pending = Request();
        Assert.True(m_runtime.interactions.Query(pending).canExecute);
        source.CreateObject("New root");
        Assert.Equal(EditorActionStatus.Conflict, m_runtime.interactions.Execute(pending).status);
        Assert.Same(source, child.scene);
        Assert.False(m_runtime.interactions.history.canUndo);
        move.expectedSources[0].hierarchyRevision = Snapshot(child).hierarchyRevision;
        Assert.True(m_runtime.interactions.Execute(Request()).succeeded);
        Assert.Equal([first, child], destination.GetObjects());
        Assert.Null(child.transform.parent);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Same(source, child.scene);
    }

    [Fact]
    public async Task HierarchyUndoRestoresOnlyAffectedPlacements()
    {
        GameScene scene = CreateScene();
        GameObject firstParent = scene.CreateObject("First");
        GameObject secondParent = scene.CreateObject("Second");
        GameObject child = scene.CreateObject("Child");
        child.transform.SetParent(firstParent.transform);
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        System.Collections.Generic.IReadOnlyList<SceneObjectSnapshot> snapshots = queries.GetObjects(EditorObjectReference.Capture(scene));
        SceneObjectSnapshot source = Assert.Single(snapshots, snapshot => snapshot.reference == EditorObjectReference.Capture(child));
        SceneObjectSnapshot destination = Assert.Single(
            snapshots,
            snapshot => snapshot.reference == EditorObjectReference.Capture(secondParent)
        );
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.MoveGameObjectsAsync([source], destination, ScenePlacement.Inside)).status);
        Assert.Same(secondParent.transform, child.transform.parent);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Same(firstParent.transform, child.transform.parent);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Same(secondParent.transform, child.transform.parent);
    }

    [Fact]
    public async Task SystemHistoryPreservesIdentityStateAndExplicitOrder()
    {
        GameScene scene = CreateScene();
        HistorySystem first = AddTrackedElement<HistorySystem>(scene, SceneActionIDs.ADD_SYSTEM);
        HistorySystem second = AddTrackedElement<HistorySystem>(scene, SceneActionIDs.ADD_SYSTEM);
        first.value = 30;
        Guid firstID = first.identity.persistentID;
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(second))
        );
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.SetSystemIndexAsync(snapshot, 0)).status);
        Assert.Equal(0, scene.GetSystemIndex(second));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(1, scene.GetSystemIndex(second));
        SceneObjectSnapshot reset = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(EditorObjectReference.Capture(first)));
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.ResetSystemsAsync([reset])).status);
        Assert.Equal(11, first.value);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(30, first.value);
        RemoveTrackedElement(first, SceneActionIDs.REMOVE_SYSTEM);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        HistorySystem restored = Assert.IsType<HistorySystem>(IdentityAllocator.current.Get<GameSystem>(firstID));
        Assert.Equal(30, restored.value);
    }

    [Fact]
    public async Task SceneDocumentUndoRecreatesTheSameLogicalScene()
    {
        SceneEditResult creation = await m_edits.CreateSceneAsync();
        Assert.Equal(SceneEditStatus.Applied, creation.status);
        EditorObjectReference reference = Assert.Single(creation.createdObjects);
        GameScene scene = Assert.IsType<GameScene>(IdentityAllocator.current.Get<GameScene>(reference.persistentID));
        scene.CreateObject("Persistent");
        Guid sceneID = scene.identity.persistentID;
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(reference));
        Assert.Same(scene, SceneManager.activeScene);
        Assert.Equal(SceneEditStatus.NoChange, (await m_edits.SetActiveSceneAsync(snapshot)).status);
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.CloseSceneAsync(snapshot)).status);
        Assert.Equal(SceneEditStatus.TargetUnavailable, (await m_edits.CloseSceneAsync(snapshot)).status);
        Assert.Empty(SceneManager.loadedScenes);
        Assert.Null(IdentityAllocator.current.Get<GameScene>(sceneID));
        Assert.True(m_runtime.interactions.history.canUndo, m_runtime.interactions.history.undoUnavailableReason);
        EditorHistoryResult undo = m_runtime.interactions.history.Undo();
        Assert.True(undo.succeeded, undo.message);
        GameScene restored = Assert.IsType<GameScene>(IdentityAllocator.current.Get<GameScene>(sceneID));
        Assert.True(restored.isLoaded);
        Assert.Equal("Persistent", Assert.Single(restored.GetObjects()).name);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Empty(SceneManager.loadedScenes);
        Assert.Null(IdentityAllocator.current.Get<GameScene>(sceneID));
    }

    [Fact]
    public async Task SceneHistoryRemainsUsableAfterHostTypeCacheRefresh()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Before");
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        Assert.True(
            (await m_edits.RenameGameObjectAsync(
                queries.FindHierarchyTarget(EditorObjectReference.Capture(gameObject))!,
                "After"
            )).succeeded
        );
        m_host.types.Rebuild();
        _ = m_runtime.panelCount;
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal("Before", gameObject.name);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal("After", gameObject.name);
    }

    [Fact]
    public async Task SceneRenameUsesTheSameScalarHistoryContractAsGameObjectRename()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Object Before");
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        Assert.True(
            (await m_edits.RenameSceneAsync(
                queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))!,
                "Scene After"
            )).succeeded
        );
        Assert.True(
            (await m_edits.RenameGameObjectAsync(
                queries.FindHierarchyTarget(EditorObjectReference.Capture(gameObject))!,
                "Object After"
            )).succeeded
        );
        Assert.Equal("Scene After", scene.name);
        Assert.Equal("Object After", gameObject.name);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal("Object Before", gameObject.name);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.StartsWith("Untitled", scene.name, StringComparison.Ordinal);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal("Scene After", scene.name);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal("Object After", gameObject.name);
    }

    [Fact]
    public async Task MetadataBatchRejectsStaleValuesAndUndoesTogether()
    {
        GameScene scene = CreateScene();
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot Capture(GameObject target)
            => Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(EditorObjectReference.Capture(target)));

        SceneObjectSnapshot firstBefore = Capture(first);
        SceneObjectSnapshot secondBefore = Capture(second);
        second.name = "Renamed externally";
        var layer = new GameLayer(6);
        SceneEditResult rejected = await m_edits.SetMetadataAsync(
            [new SceneMetadataAssignment(firstBefore, name: "Lamp", layer: layer), new SceneMetadataAssignment(secondBefore, name: "Rig")]
        );
        Assert.Equal(SceneEditStatus.Conflict, rejected.status);
        Assert.Equal("First", first.name);
        Assert.Equal(GameLayer.defaultLayer, first.layer);

        IEditorHistory history = m_runtime.interactions.history;
        Assert.True(
            (await m_edits.SetMetadataAsync(
                [
                    new SceneMetadataAssignment(firstBefore, name: "Lamp", layer: layer),
                    new SceneMetadataAssignment(Capture(second), name: "Rig")
                ]
            )).succeeded
        );
        Assert.Equal(("Lamp", layer, "Rig"), (first.name, first.layer, second.name));
        Assert.True(history.Undo().succeeded);
        Assert.Equal(("First", GameLayer.defaultLayer, "Renamed externally"), (first.name, first.layer, second.name));
    }

    [Fact]
    public async Task GameObjectTagUndoAndRedoRefreshSceneQueries()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Tagged");
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        EditorObjectReference reference = EditorObjectReference.Capture(gameObject);
        SceneObjectSnapshot before = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(reference));
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.SetGameObjectTagAsync(before, "Player")).status);
        Assert.Equal(SceneEditStatus.Conflict, (await m_edits.SetGameObjectTagAsync(before, "Enemy")).status);
        SceneObjectSnapshot current = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(reference));
        Assert.Equal(SceneEditStatus.NoChange, (await m_edits.SetGameObjectTagAsync(current, "Player")).status);
        Assert.Equal("Player", gameObject.tag);
        Assert.Same(gameObject, scene.FindObjectWithTag("Player"));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(GameObject.DEFAULT_TAG, gameObject.tag);
        Assert.Null(scene.FindObjectWithTag("Player"));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal("Player", gameObject.tag);
        Assert.Same(gameObject, scene.FindObjectWithTag("Player"));
    }

    [Fact]
    public async Task GameObjectLayerUndoAndRedoRefreshSceneQueries()
    {
        GameScene scene = CreateScene();
        GameObject gameObject = scene.CreateObject("Layered");
        var gameplay = new GameLayer(6);
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        SceneObjectSnapshot target = Assert.IsType<SceneObjectSnapshot>(
            queries.FindHierarchyTarget(EditorObjectReference.Capture(gameObject))
        );
        Assert.Equal(SceneEditStatus.Applied, (await m_edits.SetGameObjectLayerAsync(target, gameplay)).status);
        Assert.Equal(gameplay, gameObject.layer);
        Assert.Same(gameObject, scene.FindObjectWithLayer(gameplay));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Equal(GameLayer.defaultLayer, gameObject.layer);
        Assert.Null(scene.FindObjectWithLayer(gameplay));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Equal(gameplay, gameObject.layer);
        Assert.Same(gameObject, scene.FindObjectWithLayer(gameplay));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Guid AddAndRemoveReloadableComponent(
        GameObject owner,
        TextAsset? asset,
        bool rejectRestore
    ) {
        Type type = new TypeRef(Guid.Parse("9f67d41e-082b-46d5-aaf0-dfc76c693182")).Resolve(m_host.types);
        GameComponent component = owner.AddComponent(type);
        type.GetProperty("value")!.SetValue(component, 73);
        type.GetProperty("asset")!.SetValue(component, asset);
        type.GetProperty("rejectRestore")!.SetValue(component, rejectRestore);
        Guid id = component.identity.persistentID;
        RemoveTrackedElement(component, SceneActionIDs.REMOVE_COMPONENT);
        return id;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AssertRejectedHistoryModule() => Assert.ThrowsAny<Exception>(() => ReloadHistoryModule(install: true));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AssertRecoveredValue(Guid id)
    {
        GameComponent component = Assert.IsAssignableFrom<GameComponent>(m_session.scenes.Find<GameComponent>(id));
        Assert.IsNotType<MissingGameComponent>(component);
        Assert.Equal(73, component.GetType().GetProperty("value")!.GetValue(component));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Guid AddAndRemoveReloadableSystem(GameScene scene)
    {
        Type type = new TypeRef(Guid.Parse("92dd722d-f4ce-468d-8f6d-056cf5b1f79b")).Resolve(m_host.types);
        GameSystem system = scene.AddSystem(type);
        type.GetProperty("value")!.SetValue(system, 92);
        Guid id = system.identity.persistentID;
        RemoveTrackedElement(system, SceneActionIDs.REMOVE_SYSTEM);
        return id;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AssertRecoveredSystem(Guid id)
    {
        GameSystem system = Assert.IsAssignableFrom<GameSystem>(m_session.scenes.Find<GameSystem>(id));
        Assert.IsNotType<MissingGameSystem>(system);
        Assert.Equal(92, system.GetType().GetProperty("value")!.GetValue(system));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AssertRecoveredComponent(
        Guid componentID,
        Guid assetID,
        int missingRuntimeID
    ) {
        GameComponent component = Assert.IsAssignableFrom<GameComponent>(m_session.scenes.Find<GameComponent>(componentID));
        Assert.IsNotType<MissingGameComponent>(component);
        Assert.NotEqual(missingRuntimeID, component.identity.runtimeID);
        Assert.Equal(73, component.GetType().GetProperty("value")!.GetValue(component));
        TextAsset asset = Assert.IsType<TextAsset>(component.GetType().GetProperty("asset")!.GetValue(component));
        Assert.False(asset.isMissing);
        Assert.Equal(assetID, asset.identity.persistentID);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReloadHistoryModule(bool install)
    {
        DotNetModuleSource request = CreateHistoryRequest();
        using AssemblyReloadSession reload = install
                                             ? m_host.modules.BeginReload([request])
                                             : m_host.modules.BeginReload([], [request.moduleName]);
        _ = m_reloads.Execute(reload);
    }

    private DotNetModuleSource CreateHistoryRequest()
        => new()
    {
        moduleName = "SceneHistoryRecovery",
        artifactRootDirectory = Path.Combine(m_projectRoot, "Library", "Modules"),
        mainAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Modules", "SceneReload", "Inno.Scene.Reload.TestModule.dll"),
        domain = AssemblyDomain.InnoPlugin,
        scope = AssemblyScope.Runtime
    };

    private TModule GetModule<TModule>(EditorInteractionRuntime runtime)
        where TModule : class
    {
        Assert.True(runtime.interactions.TryGetModule(out TModule? module));
        return Assert.IsAssignableFrom<TModule>(module);
    }

    private EditorInteractionRuntime OpenProject()
    {
        var runtime = new EditorInteractionRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_host.types,
            m_host.logs,
            [
                m_host.types,
                m_host.serialization,
                m_session,
                m_session.identities,
                m_assets,
                m_reloads,
                m_settings,
                new SceneDocumentStore()
            ],
            builtIns: [
                ..Inno.Editor.Scene.SceneModuleRegistrations.modules
            ]
        );
        runtime.Start();
        _ = runtime.panelCount;
        return runtime;
    }

    private GameScene CreateScene() => m_session.scenes.LoadNewSceneAdditive();

    private sealed class ExternalContentChange(
        Action activate,
        Action restore
    ) : IGenerationChange
    {
        public void PrepareForActivation() {}

        public void Apply() => activate();

        public void Complete() {}

        public void RollbackStructure() {}

        public void RestorePreviousState() => restore();
    }

    private sealed class ExternalRecoveryOrder(Func<bool> externalCandidateActive) : IEditorReloadParticipant, IGenerationChange
    {
        public IGenerationChange Capture(AssemblyReloadContext context) => this;

        public void RefreshDiagnostics() {}

        public void PrepareForActivation() => Assert.False(externalCandidateActive());

        public void Apply()
        {
            Assert.True(externalCandidateActive());
            throw new InvalidOperationException("Rejected domain candidate.");
        }

        public void RollbackStructure() => Assert.True(externalCandidateActive());

        public void RestorePreviousState()
        {
            Assert.False(externalCandidateActive());
            restored = true;
        }

        public void Complete() => Assert.Fail("Failed candidate cannot commit.");

        internal bool restored { get; private set; }
    }
}

internal enum CoupledHistoryMode
{
    Base,
    Overlay
}
