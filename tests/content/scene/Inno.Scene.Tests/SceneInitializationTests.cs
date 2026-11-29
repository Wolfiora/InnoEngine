using System;
using Xunit;

namespace Inno.Scene.Tests;

[Collection(SceneTestsCollection.C_NAME)]
public sealed class SceneInitializationTests : IDisposable
{
    private readonly IDisposable m_scope;

    public SceneInitializationTests(SceneTestsFixture fixture)
    {
        m_scope = fixture.world.EnterScope();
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

    public void Dispose()
    {
        SceneManager.UnloadAllScenes();
        m_scope.Dispose();
    }
}
