using System;
using Xunit;
using Inno.Scene.Components;

namespace Inno.Scene.Tests;

[Collection(SceneTestsCollection.NAME)]
public sealed class SceneInitializationTests : IDisposable
{
    private readonly SceneWorld m_world;
    private readonly IDisposable m_scope;

    public SceneInitializationTests(SceneTestsFixture fixture)
    {
        m_world = fixture.world;
        m_scope = m_world.EnterScope();
    }

    [Fact]
    public void InitialValuesPrecedeActivationAndExistingScenesAreNotInitializedTwice()
    {
        var scene = new GameScene("Candidate");
        InitialStateBehavior behavior = scene.CreateObject().AddComponent<InitialStateBehavior>();
        Assert.Equal(-1, behavior.observedAwake);
        SceneManager.LoadSceneAdditive(scene, initialize: candidate =>
        {
            Assert.False(candidate.isLoaded);
            behavior.value = 37;
        });
        Assert.Equal(37, behavior.observedAwake);
        Assert.Throws<InvalidOperationException>(() => SceneManager.LoadSceneAdditive(scene, initialize: _ => behavior.value = 99));
        Assert.Equal(37, behavior.value);
        Assert.False(scene.isDestroyed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparationAndActivationFailuresDestroyOnlyTheCandidate(bool duringActivation)
    {
        GameScene previous = SceneManager.LoadNewScene("Previous");
        var candidate = new GameScene("Candidate");
        InitialStateBehavior behavior = candidate.CreateObject().AddComponent<InitialStateBehavior>();
        Assert.Throws<InvalidOperationException>(() => SceneManager.LoadSceneAdditive(candidate, initialize: _ =>
        {
            behavior.value = 23;
            if (!duringActivation)
            {
                throw new InvalidOperationException("Candidate preparation failed.");
            }
            behavior.failActivation = true;
        }));
        Assert.True(candidate.isDestroyed);
        Assert.True(behavior.isDestroyed);
        Assert.False(previous.isDestroyed);
        Assert.Same(previous, SceneManager.activeScene);
    }

    [Fact]
    public void FailedSceneReplacementPreservesThePublishedSceneSet()
    {
        GameScene previous = SceneManager.LoadNewScene("Previous");
        GameScene additive = SceneManager.LoadNewSceneAdditive("Additive", makeActive: false);
        var candidate = new GameScene("Candidate");
        InitialStateBehavior behavior = candidate.CreateObject().AddComponent<InitialStateBehavior>();
        behavior.failActivation = true;

        Assert.Throws<InvalidOperationException>(() => SceneManager.LoadScene(candidate));

        Assert.True(candidate.isDestroyed);
        Assert.True(behavior.isDestroyed);
        Assert.Same(previous, SceneManager.activeScene);
        Assert.Equal([previous, additive], SceneManager.loadedScenes);
    }

    [Fact]
    public void CommittedBindingSeesAdditionsAtTheEndOfTheLifecycleStage()
    {
        GameScene scene = SceneManager.LoadNewScene("Bindings");
        GameObject removed = scene.CreateObject("Removed");
        var system = new BindingProbeSystem { removed = removed };
        scene.AddSystem(system);

        m_world.Update(0);

        GameObject added = Assert.IsType<GameObject>(system.added);
        Assert.Same(added, SceneManager.FindCommitted<GameObject>(added.identity.persistentID));
        Assert.Same(added.transform, SceneManager.FindCommitted<Transform>(added.transform.identity.runtimeIdentity!.Value));
        Assert.Equal([added], scene.GetObjects());
    }

    [Fact]
    public void FailedSystemRetirementReleasesTheRestOfTheOldSceneAfterPublication()
    {
        GameScene previous = SceneManager.LoadNewScene("Previous");
        var failing = new BindingProbeSystem { failOnDestroy = true };
        var survivor = new BindingProbeSystem();
        previous.AddSystem(failing);
        previous.AddSystem(survivor);
        m_world.Update(0);
        var candidate = new GameScene("Candidate");

        Assert.Throws<InvalidOperationException>(() => SceneManager.LoadScene(candidate));

        Assert.Same(candidate, Assert.Single(SceneManager.loadedScenes));
        Assert.Same(candidate, SceneManager.activeScene);
        Assert.True(previous.isDestroyed);
        Assert.True(failing.isDestroyed);
        Assert.True(survivor.isDestroyed);
        Assert.Null(m_world.Find<GameSystem>(survivor.identity.persistentID));
    }

    [Fact]
    public void SuspendedWorldDefersAwakeUntilItsFirstAdmittedFrame()
    {
        var scene = new GameScene("Candidate");
        InitialStateBehavior behavior = scene.CreateObject().AddComponent<InitialStateBehavior>();
        behavior.value = 37;

        using (m_world.SuspendLifecycle())
        {
            m_world.LoadSceneAdditive(scene);
            m_world.Update(0.016f);
            Assert.Equal(-1, behavior.observedAwake);
        }

        Assert.Equal(-1, behavior.observedAwake);
        m_world.Update(0.016f);
        Assert.Equal(37, behavior.observedAwake);
    }

    public void Dispose()
    {
        SceneManager.UnloadAllScenes();
        m_scope.Dispose();
    }
}
