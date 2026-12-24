using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Scene.Components;

namespace Inno.Scene.Tests;

[Collection(nameof(SceneTestsCollection))]
public sealed class SceneFacadeTests : IDisposable
{
    private readonly IDisposable m_sceneScope;

    public SceneFacadeTests(SceneTestsFixture fixture)
    {
        m_sceneScope = fixture.world.EnterScope();
    }

    [Fact]
    public void ChildSiblingReorderInvalidatesTheSameSceneHierarchyView()
    {
        var scene = new GameScene("Child Order");
        Transform parent = scene.CreateObject("Parent").transform;
        Transform first = scene.CreateObject("First").transform;
        Transform second = scene.CreateObject("Second").transform;
        first.SetParent(parent);
        second.SetParent(parent);
        ulong before = scene.hierarchyRevision;
        second.SetSiblingIndex(0);
        Assert.True(scene.hierarchyRevision > before);
        Assert.Equal(0, second.siblingIndex);
        Assert.Equal(1, first.siblingIndex);
        before = scene.hierarchyRevision;
        second.SetSiblingIndex(0);
        Assert.Equal(before, scene.hierarchyRevision);

        second.SetParent(null);
        Assert.Equal(0, first.siblingIndex);
        second.SetParent(parent);
        Assert.Equal(1, second.siblingIndex);
    }

    public void Dispose()
    {
        World.UnloadAllScenes();
        m_sceneScope.Dispose();
    }

    [Fact]
    public void NameAndTagQueriesTrackObjectMetadataChangesInStorageOrder()
    {
        var scene = new GameScene("Queries");
        GameObject first = scene.CreateObject("First");
        GameObject second = scene.CreateObject("Second");
        first.tag = "Player";
        second.tag = "Player";

        Assert.Same(first, scene.FindObject("First"));
        Assert.Same(first, scene.FindObjectWithTag("Player"));
        Assert.Equal([first, second], scene.FindObjectsWithTag("Player"));

        first.name = "Renamed";
        first.tag = "Enemy";

        Assert.Null(scene.FindObject("First"));
        Assert.Same(first, scene.FindObject("Renamed"));
        Assert.Same(second, scene.FindObjectWithTag("Player"));
        Assert.Equal([second], scene.FindObjectsWithTag("Player"));
        Assert.Equal([first], scene.FindObjectsWithTag("Enemy"));
    }

    [Fact]
    public void TagRejectsEmptyValuesAndTrimsSurroundingWhitespace()
    {
        var scene = new GameScene("Tags");
        GameObject gameObject = scene.CreateObject("Object");

        gameObject.tag = "  Player  ";

        Assert.Equal("Player", gameObject.tag);
        Assert.Throws<ArgumentException>(() => gameObject.tag = "   ");
        Assert.Throws<ArgumentException>(() => scene.FindObjectWithTag(string.Empty));
    }

    [Fact]
    public void LoadedScenesCanBeReorderedWithoutChangingTheActiveScene()
    {
        var first = new GameScene("First");
        var second = new GameScene("Second");
        var third = new GameScene("Third");
        World.LoadSceneAdditive(first);
        World.LoadSceneAdditive(second);
        World.LoadSceneAdditive(third);

        World.SetSceneIndex(first, 2);

        Assert.Equal([second, third, first], World.loadedScenes);
        Assert.Equal(2, World.GetSceneIndex(first));
        Assert.Same(third, World.activeScene);
    }

    [Fact]
    public void ComponentsCanBeReorderedIncludingTransform()
    {
        var scene = new GameScene("Components");
        GameObject gameObject = scene.CreateObject("Object");
        OrderComponentA first = gameObject.AddComponent<OrderComponentA>();
        OrderComponentB second = gameObject.AddComponent<OrderComponentB>();

        gameObject.SetComponentIndex(second, 1);

        Assert.Equal(
            [typeof(Transform), typeof(OrderComponentB), typeof(OrderComponentA)],
            gameObject.GetComponents().Select(static component => component.GetType())
        );
        Assert.Equal(1, gameObject.GetComponentIndex(second));

        gameObject.SetComponentIndex(gameObject.transform, 2);

        Assert.Equal(
            [typeof(OrderComponentB), typeof(OrderComponentA), typeof(Transform)],
            gameObject.GetComponents().Select(static component => component.GetType())
        );
        Assert.Equal(2, gameObject.GetComponentIndex(gameObject.transform));
    }

    [Fact]
    public void TransformCannotBeDisabledOrRemovedIndependently()
    {
        var scene = new GameScene("Transform");
        GameObject owner = scene.CreateObject("Actor");
        GameBehavior behavior = owner.GetComponent<GameBehavior>();

        Assert.Same(owner.transform, behavior);
        Assert.Throws<InvalidOperationException>(() => behavior.enabled = false);
        Assert.Throws<InvalidOperationException>(() => owner.RemoveComponent(behavior));
        Assert.Throws<InvalidOperationException>(() => owner.AddComponent<Transform>());

        owner.SetActive(false);
        Assert.True(behavior.enabled);
        Assert.False(behavior.isActiveAndEnabled);
        Assert.Same(behavior, Assert.Single(owner.GetComponents()));
        Assert.True(scene.DestroyObject(owner));
        Assert.True(behavior.isDestroyed);
    }

    [Fact]
    public void DestroyObjectInvalidatesFacade()
    {
        var scene = new GameScene("Test");
        GameObject gameObject = scene.CreateObject("Cube");

        Assert.True(scene.DestroyObject(gameObject));

        Assert.False(gameObject.isRuntimeValid);
        Assert.Empty(scene.GetObjects());
        Assert.Throws<InvalidOperationException>(() => gameObject.GetComponent<Transform>());
    }

    [Fact]
    public void DestroyObjectUnlinksTransformHierarchy()
    {
        var scene = new GameScene("Test");
        GameObject parent = scene.CreateObject("Parent");
        GameObject child = scene.CreateObject("Child");
        child.GetComponent<Transform>().SetParent(parent.GetComponent<Transform>());
        Assert.True(scene.DestroyObject(parent));

        Assert.False(parent.isRuntimeValid);
        Assert.False(child.isRuntimeValid);
        Assert.Empty(scene.GetObjects());
    }

    [Fact]
    public void GameBehaviorLifecycleDispatchesLifecycleCallbacks()
    {
        var scene = new GameScene("Test");
        GameObject gameObject = scene.CreateObject("Actor");
        TestBehaviour behaviour = gameObject.AddComponent<TestBehaviour>();
        World.LoadScene(scene);

        World.FixedUpdate(0.02f);
        World.Update(0.016f);
        World.LateUpdate(0.016f);

        Assert.Equal(1, behaviour.awakeCount);
        Assert.Equal(1, behaviour.startCount);
        Assert.Equal(1, behaviour.enableCount);
        Assert.Equal(1, behaviour.fixedUpdateCount);
        Assert.Equal(1, behaviour.updateCount);
        Assert.Equal(1, behaviour.lateUpdateCount);

        behaviour.enabled = false;
        Assert.Equal(1, behaviour.disableCount);
        World.Update(0.016f);

        Assert.Equal(1, behaviour.disableCount);
    }

    [Fact]
    public void GameBehaviorLifecycleStartsLateOnlyBehaviorWithoutDispatchingUpdate()
    {
        var scene = new GameScene("Phase-indexed Behaviors");
        GameObject gameObject = scene.CreateObject("Late Actor");
        LateOnlyBehaviour behaviour = gameObject.AddComponent<LateOnlyBehaviour>();
        World.LoadScene(scene);

        World.Update(0.016f);
        World.LateUpdate(0.016f);

        Assert.Equal(1, behaviour.startCount);
        Assert.Equal(1, behaviour.lateUpdateCount);
    }

    [Fact]
    public void ResetComponentUsesVirtualDispatchAndExplicitBaseCall()
    {
        var scene = new GameScene("Test");
        GameObject gameObject = scene.CreateObject("Actor");

        DerivedResetComponent component = gameObject.AddComponent<DerivedResetComponent>();

        Assert.Equal(1, component.baseResetCount);
        Assert.Equal(1, component.derivedResetCount);

        gameObject.ResetComponent(component);

        Assert.Equal(2, component.baseResetCount);
        Assert.Equal(2, component.derivedResetCount);
    }

    [Fact]
    public void WorldLoadSceneReplacesActiveScene()
    {
        var first = new GameScene("First");
        var second = new GameScene("Second");

        World.LoadScene(first);
        World.LoadScene(second);

        Assert.False(first.isLoaded);
        Assert.True(second.isLoaded);
        Assert.Same(second, World.activeScene);
    }

    private sealed class TestBehaviour : GameBehavior
    {
        public int awakeCount;
        public int startCount;
        public int updateCount;
        public int fixedUpdateCount;
        public int lateUpdateCount;
        public int enableCount;
        public int disableCount;

        protected override void Awake() => awakeCount++;

        protected override void Start() => startCount++;

        protected override void Update() => updateCount++;

        protected override void FixedUpdate() => fixedUpdateCount++;

        protected override void LateUpdate() => lateUpdateCount++;

        protected override void OnEnable() => enableCount++;

        protected override void OnDisable() => disableCount++;

        protected override void Reset()
        {
            awakeCount = 0;
            startCount = 0;
            updateCount = 0;
            fixedUpdateCount = 0;
            lateUpdateCount = 0;
            enableCount = 0;
            disableCount = 0;
        }
    }

    private sealed class LateOnlyBehaviour : GameBehavior
    {
        public int startCount;
        public int lateUpdateCount;

        protected override void Start() => startCount++;

        protected override void LateUpdate() => lateUpdateCount++;
    }

    // Open: DerivedResetComponent derives from it.
    private class BaseResetComponent : GameBehavior
    {
        public int baseResetCount;

        protected override void Reset() => baseResetCount++;
    }

    private sealed class DerivedResetComponent : BaseResetComponent
    {
        public int derivedResetCount;

        protected override void Reset()
        {
            base.Reset();
            derivedResetCount++;
        }
    }
}
