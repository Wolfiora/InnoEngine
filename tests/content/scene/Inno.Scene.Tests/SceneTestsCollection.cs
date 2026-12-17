using Xunit;

namespace Inno.Scene.Tests;

[CollectionDefinition(nameof(SceneTestsCollection))]
public sealed class SceneTestsCollection : ICollectionFixture<SceneTestsFixture>;
