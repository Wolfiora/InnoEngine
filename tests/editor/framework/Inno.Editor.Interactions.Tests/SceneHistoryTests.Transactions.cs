using System;
using Xunit;
using Inno.Assets;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Interactions.Tests;

public sealed partial class SceneHistoryTests
{
    [Fact]
    public void PrefabInstantiationAndPropertyBatchRestoresTheSameInstanceIdentity()
    {
        GameScene scene = CreateScene();
        GameObject source = scene.CreateObject("Template");
        source.AddComponent<HistoryComponent>();
        IEditorSceneWorkspace documents = Assert.IsAssignableFrom<IEditorSceneWorkspace>(SceneHistoryProbe.documents);
        string path = documents.SavePrefab(source, "Prefabs");
        PrefabAsset prefab = m_assets.Load<PrefabAsset>(AssetPath.Project(path));
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction batch = m_runtime.interactions.history.BeginTransaction("Instantiate configured prefab"))
        {
            GameObject created = m_edits.InstantiatePrefab(prefab, scene);
            objectID = created.identity.persistentID;
            HistoryComponent component = created.GetComponent<HistoryComponent>()!;
            componentID = component.identity.persistentID;
            Assert.True(m_edits.ChangeProperty(component, nameof(HistoryComponent.value), () => component.value = 27, "Configure prefab"));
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
    public void FailedDependentRedoCompensatesCreatedObjectsAndCanRetry()
    {
        GameScene scene = CreateScene();
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction batch = m_runtime.interactions.history.BeginTransaction("Create configured object"))
        {
            GameObject created = m_edits.CreateGameObject(scene);
            objectID = created.identity.persistentID;
            RejectedHistoryComponent component = (RejectedHistoryComponent)m_edits.AddComponent(created, typeof(RejectedHistoryComponent));
            componentID = component.identity.persistentID;
            Assert.True(m_edits.ChangeProperty(component, nameof(RejectedHistoryComponent.value), () => component.value = 42, "Set value"));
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
    public void DependentCreationBatchRestoresIdentitiesAndReferences(bool nested)
    {
        GameScene scene = CreateScene();
        HistoryReferenceComponent references = scene.CreateObject("Observer").AddComponent<HistoryReferenceComponent>();
        Guid objectID;
        Guid componentID;
        using (EditorHistoryTransaction outer = m_runtime.interactions.history.BeginTransaction("Create configured object"))
        {
            GameObject created = m_edits.CreateGameObject(scene);
            objectID = created.identity.persistentID;
            using EditorHistoryTransaction? inner = nested ? m_runtime.interactions.history.BeginTransaction("Configure") : null;
            HistoryComponent component = (HistoryComponent)m_edits.AddComponent(created, typeof(HistoryComponent));
            componentID = component.identity.persistentID;
            Assert.True(m_edits.ChangeProperty(component, nameof(HistoryComponent.value), () => component.value = 42, "Set value"));
            Assert.True(
                m_edits.ChangeProperty(
                    references,
                    nameof(HistoryReferenceComponent.targetComponent),
                    () => references.targetComponent = component,
                    "Set reference"
                )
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
}
