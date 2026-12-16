using System;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Editor.Core;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Interactions.Tests;

public sealed partial class SceneHistoryTests
{
    [Fact]
    public async Task PrefabInstantiationAndPropertyBatchRestoresTheSameInstanceIdentity()
    {
        GameScene scene = CreateScene();
        GameObject source = scene.CreateObject("Template");
        source.AddComponent<HistoryComponent>();
        IEditorSceneWorkspace documents = GetModule<IEditorSceneWorkspace>(m_runtime);
        string path = documents.SavePrefab(source, "Prefabs");
        PrefabAsset prefab = m_assets.Load<PrefabAsset>(AssetPath.Project(path));
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction batch = m_runtime.interactions.history.BeginTransaction("Instantiate configured prefab"))
        {
            SceneQueries queries = GetModule<SceneQueries>(m_runtime);
            SceneEditResult result = await m_edits.InstantiatePrefabAsync(
                prefab.identity.persistentID,
                queries.FindHierarchyTarget(EditorObjectReference.Capture(scene))!
            );
            Assert.True(result.succeeded, result.message);
            objectID = Assert.Single(result.createdObjects).persistentID;
            GameObject created = Assert.IsType<GameObject>(m_session.identities.Get<GameObject>(objectID));
            HistoryComponent component = created.GetComponent<HistoryComponent>()!;
            componentID = component.identity.persistentID;
            Assert.True((await SetPropertyAsync(component, nameof(HistoryComponent.value), "27")).succeeded);
            batch.Commit();
        }
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Null(m_session.identities.Get<GameObject>(objectID));
        EditorHistoryResult redo = m_runtime.interactions.history.Redo();
        Assert.True(redo.succeeded, redo.message);
        HistoryComponent componentAfter = Assert.IsType<HistoryComponent>(m_session.identities.Get<GameComponent>(componentID));
        Assert.Equal(objectID, componentAfter.gameObject.identity.persistentID);
        Assert.Equal(27, componentAfter.value);
        Assert.Equal(7, source.GetComponent<HistoryComponent>()!.value);
    }

    [Fact]
    public async Task FailedDependentRedoCompensatesCreatedObjectsAndCanRetry()
    {
        GameScene scene = CreateScene();
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction batch = m_runtime.interactions.history.BeginTransaction("Create configured object"))
        {
            GameObject created = CreateTrackedObject(scene);
            objectID = created.identity.persistentID;
            RejectedHistoryComponent component = AddTrackedElement<RejectedHistoryComponent>(created, SceneActionIDs.ADD_COMPONENT);
            componentID = component.identity.persistentID;
            Assert.True((await SetPropertyAsync(component, nameof(RejectedHistoryComponent.value), "42")).succeeded);
            batch.Commit();
        }
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        RejectedHistoryComponent.reject = true;
        try
        {
            EditorHistoryResult result = m_runtime.interactions.history.Redo();
            Assert.False(result.succeeded);
            Assert.True(result.statePreserved, result.message);
            Assert.False(m_runtime.interactions.history.isFaulted);
            Assert.Null(m_session.identities.Get<GameObject>(objectID));
            Assert.Null(m_session.identities.Get<GameComponent>(componentID));
            Assert.Equal("Create configured object", m_runtime.interactions.history.redoName);
        }
        finally
        {
            RejectedHistoryComponent.reject = false;
        }
        EditorHistoryResult retry = m_runtime.interactions.history.Redo();
        Assert.True(retry.succeeded, retry.message);
        RejectedHistoryComponent restored = Assert.IsType<RejectedHistoryComponent>(m_session.identities.Get<GameComponent>(componentID));
        Assert.Equal(objectID, restored.gameObject.identity.persistentID);
        Assert.Equal(42, restored.value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DependentCreationBatchRestoresIdentitiesAndReferences(bool nested)
    {
        GameScene scene = CreateScene();
        HistoryReferenceComponent references = scene.CreateObject("Observer").AddComponent<HistoryReferenceComponent>();
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction outer = m_runtime.interactions.history.BeginTransaction("Create configured object"))
        {
            GameObject created = CreateTrackedObject(scene);
            objectID = created.identity.persistentID;
            using EditorHistoryTransaction? inner = nested ? m_runtime.interactions.history.BeginTransaction("Configure") : null;
            HistoryComponent component = AddTrackedElement<HistoryComponent>(created, SceneActionIDs.ADD_COMPONENT);
            componentID = component.identity.persistentID;
            Assert.True((await SetPropertyAsync(component, nameof(HistoryComponent.value), "42")).succeeded);
            Assert.True(
                (await SetPropertyAsync(
                    references,
                    nameof(HistoryReferenceComponent.targetComponent),
                    ReferenceJson(EditorObjectReference.Capture(component))
                )).succeeded
            );
            inner?.Commit();
            outer.Commit();
        }

        Assert.Equal("Create configured object", m_runtime.interactions.history.undoName);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Null(m_session.identities.Get<GameObject>(objectID));
        Assert.Null(references.targetComponent);
        Assert.False(m_runtime.interactions.history.canUndo);
        Assert.True(m_runtime.interactions.history.canRedo, m_runtime.interactions.history.redoUnavailableReason);
        EditorHistoryResult result = m_runtime.interactions.history.Redo();
        Assert.True(result.succeeded, result.message);
        GameObject restored = Assert.IsType<GameObject>(m_session.identities.Get<GameObject>(objectID));
        HistoryComponent restoredComponent = Assert.IsType<HistoryComponent>(m_session.identities.Get<GameComponent>(componentID));
        Assert.Same(restored, restoredComponent.gameObject);
        Assert.Equal(42, restoredComponent.value);
        Assert.Same(restoredComponent, references.targetComponent);
        Assert.False(m_runtime.interactions.history.canRedo);
    }

    private GameObject CreateTrackedObject(GameScene scene)
    {
        var request = new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)]);
        EditorActionResult result = m_runtime.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        return Assert.IsType<GameObject>(m_session.identities.Get<GameObject>(Assert.Single(result.objects).persistentID));
    }

    private TElement AddTrackedElement<TElement>(
        EngineObject owner,
        string action
    ) where TElement : EngineObject
    {
        EditorActionRequest request = m_runtime.interactions.CreateRequest(
            action,
            m_host.types.GetTypeRef(typeof(TElement)),
            [EditorObjectReference.Capture(owner)]
        );
        EditorActionResult result = m_runtime.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        return Assert.IsType<TElement>(m_session.identities.Get<TElement>(Assert.Single(result.objects).persistentID));
    }

    private void RemoveTrackedElement(
        EngineObject target,
        string action
    ) {
        var request = new EditorActionRequest(action, [EditorObjectReference.Capture(target)]);
        EditorActionResult result = m_runtime.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
    }
}
