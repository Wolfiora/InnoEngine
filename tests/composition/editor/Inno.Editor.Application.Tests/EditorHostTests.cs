using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Build.Toolchains;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Project;
using Inno.Editor.Scene;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests : IDisposable
{
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();
    private readonly string m_project = Path.Combine(Path.GetTempPath(), "InnoEditorHostTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DiscoveredSceneEditsRunWithoutLoadingPresentation()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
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
                assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
                || assembly.GetName().Name!.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal)
            )
        );
    }

    [Fact]
    public void ProjectWriteOwnershipRejectsASecondHostAndReleasesOnShutdown()
    {
        using var firstResources = new LifetimeScope();
        using var rejectedResources = new LifetimeScope();
        EditorProject retired;
        using (var first = new EditorProductSession(CreateOptions(), firstResources))
        {
            Assert.Throws<TimeoutException>(() => new EditorProductSession(CreateOptions(), rejectedResources));
            retired = first.project;
            Assert.Equal(m_project, retired.projectDirectory);
        }
        Assert.Throws<ObjectDisposedException>(() => retired.Update());
        Assert.Throws<ObjectDisposedException>(() => retired.assets);
        using var reopenedResources = new LifetimeScope();
        using var reopened = new EditorProductSession(CreateOptions(), reopenedResources);
        Assert.Equal(m_project, reopened.project.projectDirectory);
        Assert.NotSame(retired, reopened.project);
        Assert.Throws<ObjectDisposedException>(() => retired.settings);
        reopened.project.Update();
    }

    [Fact]
    public void PrecanceledStartupDoesNotCreateAProjectOrAcquireOwnership()
    {
        using var resources = new LifetimeScope();
        Assert.Throws<OperationCanceledException>(
            () => new EditorProductSession(CreateOptions(), resources, new CancellationToken(true))
        );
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
        string? projectDirectory = null,
        Assembly[]? catalogRoots = null,
        bool deferReloadsToFrameBoundary = false
    ) => new()
    {
        projectDirectory = projectDirectory ?? m_project,
        dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? m_toolchainEnvironment.ResolveExecutable("dotnet"),
        keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
        deferReloadsToFrameBoundary = deferReloadsToFrameBoundary,
        composeServices = owner =>
        [
            owner.resources.Own(
                new ScriptAuthoringSession(
                    owner.project.projectDirectory,
                    typeof(EditorHostTests).Assembly.Location,
                    owner.workerBudget
                )
            )
        ],
        createEngineHost = () =>
        {
            EngineHost engine = new EngineHostBuilder().UseMetadataSources(
                new DotNetAssemblyCatalogSource(catalogRoots ?? [typeof(EditorHostTests).Assembly]),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            ).Build();
            observeEngine?.Invoke(engine);
            return engine;
        }
    };

    private static InteractionFixture OpenInteractions(
        EditorHostOptions options,
        Func<EditorProductSession, LifetimeScope, object[]>? compose = null
    ) {
        var resources = new LifetimeScope();
        var productResources = new LifetimeScope();
        EditorProductSession product;
        try
        {
            product = resources.Own(new EditorProductSession(options, productResources));
        }
        catch
        {
            productResources.Dispose();
            throw;
        }
        try
        {
            // The fixture directly invokes module and scene APIs in the same scope as an Editor frame.
            _ = resources.Own(product.EnterExecutionScope());
            EditorInteractionRuntime runtime = resources.Own(product.CreateInteractionRuntime(compose?.Invoke(product, resources) ?? []));
            runtime.Start();
            return new InteractionFixture(resources, product, runtime);
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    private sealed class InteractionFixture(
        LifetimeScope resources,
        EditorProductSession product,
        EditorInteractionRuntime runtime
    ) : IDisposable
    {
        private float m_totalTime;

        public void Dispose() => resources.Dispose();

        internal EditorProject project => product.project;

        internal SceneWorld scenes => product.scenes;

        internal IdentityAllocator identities => product.identities;

        internal IEditorInteractionHost interactions => runtime.interactions;

        internal void PrepareShutdown() => runtime.PrepareShutdown();

        internal void Update(float deltaTime)
        {
            product.Update(deltaTime);
            m_totalTime += deltaTime;
            runtime.Update(new EditorFrame(deltaTime, m_totalTime, true));
            runtime.Flush();
        }

        internal void DrainFrameBoundary() => product.DrainFrameBoundary();
    }
}
