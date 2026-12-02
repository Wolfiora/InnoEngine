using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Build;
using Inno.Build.Toolchains;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Core;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests : IDisposable
{
    private readonly string m_project = Path.Combine(Path.GetTempPath(), "InnoEditorHostTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DiscoveredSceneEditsRunWithoutLoadingPresentation()
    {
        using EditorHost host = OpenTestHost(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject created = edits!.CreateGameObject(scene);
        Guid identity = created.identity.persistentID;
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Null(host.identities.Get<GameObject>(identity));
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.NotNull(host.identities.Get<GameObject>(identity));
        host.Update(0);
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => (
                assembly.GetName().Name!.Contains("ImGui", StringComparison.Ordinal)
                || assembly.GetName().Name!.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal)
            )
        );
    }

    [Fact]
    public void ProjectWriteOwnershipRejectsASecondHostAndReleasesOnShutdown()
    {
        using (EditorHost first = OpenTestHost(CreateOptions()))
        {
            Assert.Throws<TimeoutException>(() => OpenTestHost(CreateOptions()));
            Assert.True(first.interactions.TryGetModule(out SceneEdits? _));
        }
        using EditorHost reopened = OpenTestHost(CreateOptions());
        Assert.True(reopened.interactions.TryGetModule(out SceneEdits? _));
    }

    [Fact]
    public void PrecanceledStartupDoesNotCreateAProjectOrAcquireOwnership()
    {
        Assert.Throws<OperationCanceledException>(() => OpenTestHost(CreateOptions(), new CancellationToken(true)));
        Assert.False(Directory.Exists(m_project));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_project))
        {
            Directory.Delete(m_project, recursive: true);
        }
    }

    private EditorHostOptions CreateOptions(
        Action<EngineHost>? observeEngine = null,
        BuildSettings? defaultBuildSettings = null,
        EditorPreviewOptions? previews = null,
        EditorPlayModeHostOptions? playMode = null,
        string? automationDiscoveryDirectory = null,
        string? projectDirectory = null,
        Assembly[]? catalogRoots = null
    ) => new()
    {
        projectDirectory = projectDirectory ?? m_project,
        automationDiscoveryDirectory = automationDiscoveryDirectory,
        defaultBuildSettings = defaultBuildSettings,
        previews = previews,
        playMode = playMode,
        dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet"),
        keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
        createEngineHost = () =>
        {
            EngineHost engine = new EngineHostBuilder().UseMetadataSources(
                new DotNetAssemblyCatalogSource(catalogRoots ?? [typeof(EditorHostTests).Assembly]),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            ).Build();
            observeEngine?.Invoke(engine);
            return engine;
        },
        createScriptModuleSource = deployment => new DotNetModuleSource
        {
            artifactRootDirectory = Path.Combine(m_project, "Library", "Assemblies"),
            moduleName = deployment.moduleName,
            mainAssemblyPath = deployment.mainAssemblyPath,
            domain = deployment.domain,
            scope = deployment.scope,
            preloadAssemblyPaths = deployment.preloadAssemblyPaths,
            upstreamModuleNames = deployment.upstreamModuleNames,
            assemblyScopes = deployment.assemblyScopes,
            collectible = true
        }
    };

    private static EditorHost OpenTestHost(
        EditorHostOptions options,
        CancellationToken cancellationToken = default
    ) => EditorHost.Open(options, new LifetimeScope(), cancellationToken);
}
