using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Build.Toolchains;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Editor.Application;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Project;
using Inno.Editor.Scene;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Layers;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests : IDisposable
{
    private readonly string m_project = Path.Combine(Path.GetTempPath(), "InnoEditorHostTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DiscoveredSceneEditsRunWithoutLoadingPresentation()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        SceneObjectSnapshot destination = Assert.Single(queries!.GetScenes());
        GameObject root = host.CreateObject(scene);
        SceneEditResult stale = await edits!.CreateGameObjectAsync(destination);
        Assert.Equal(SceneEditStatus.Conflict, stale.status);
        EditorObjectReference rootReference = EditorObjectReference.Capture(root);
        SceneObjectSnapshot parent = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(rootReference));
        var position = new Vector3(2, 3, 4);
        var mixed = new SceneEditBatch(parent);
        mixed.CreateGameObject();
        mixed.MoveGameObjects([parent], ScenePlacement.Inside);
        Assert.Equal(SceneEditStatus.Rejected, edits.Query(mixed).refusal?.status);
        Assert.Equal(SceneEditStatus.Rejected, (await edits.SubmitAsync(mixed)).status);
        Assert.Equal(parent.hierarchyRevision, scene.hierarchyRevision);
        Assert.Single(queries.GetObjects(destination.reference));
        Assert.Equal(1, host.interactions.GetHistory().undoCount);
        var batch = new SceneEditBatch(parent);
        SceneObjectDraft draft = batch.CreateGameObject();
        draft.name = "Initialized Child";
        draft.localPosition = position;
        draft.tag = "  Lamp  ";
        draft.layer = new GameLayer(3);
        Assert.True(edits.Query(batch).canSubmit);
        draft.name = string.Empty;
        Assert.Equal(SceneEditStatus.Rejected, (await edits.SubmitAsync(batch)).status);
        Assert.Equal(1, host.interactions.GetHistory().undoCount);
        draft.name = "Initialized Child";
        SceneEditResult created = await edits.SubmitAsync(batch);
        Assert.Equal(SceneEditStatus.Conflict, edits.Query(batch).refusal?.status);
        Assert.Equal(SceneEditStatus.Applied, created.status);
        EditorObjectReference child = Assert.Single(created.createdObjects);
        SceneObjectSnapshot childSnapshot = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(child));
        Assert.Equal(rootReference, childSnapshot.parent);
        Assert.Equal("Initialized Child", childSnapshot.name);
        var cycle = new SceneEditBatch(childSnapshot);
        cycle.MoveGameObjects([parent], ScenePlacement.Inside);
        Assert.Equal(SceneEditStatus.Conflict, (await edits.SubmitAsync(cycle)).status);
        SceneObjectSnapshot currentParent = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(rootReference));
        var currentCycle = new SceneEditBatch(childSnapshot);
        currentCycle.MoveGameObjects([currentParent], ScenePlacement.Inside);
        Assert.Equal(SceneEditStatus.Rejected, edits.Query(currentCycle).refusal?.status);
        Assert.Equal(SceneEditStatus.Rejected, (await edits.SubmitAsync(currentCycle)).status);
        Assert.Equal(currentParent.hierarchyRevision, scene.hierarchyRevision);
        Assert.Equal(2, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Null(host.identities.Get<GameObject>(child.persistentID));
        Assert.True(host.interactions.history.Redo().succeeded);
        GameObject restored = Assert.IsType<GameObject>(host.identities.Get<GameObject>(child.persistentID));
        Assert.Same(root.transform, restored.transform.parent);
        Assert.Equal(position, restored.transform.localPosition);
        Assert.Equal("Lamp", restored.tag);
        Assert.Equal(3, restored.layer.index);
        EditorObjectReference restoredReference = EditorObjectReference.Capture(restored);
        SceneObjectSnapshot beforeRename = Assert.IsType<SceneObjectSnapshot>(queries.FindHierarchyTarget(restoredReference));
        var rename = new SceneEditBatch(beforeRename);
        rename.SetMetadata(name: "Renamed");
        rename.SetEnabled(false);
        Assert.True(edits.Query(rename).canSubmit);
        Assert.True((await edits.SubmitAsync(rename)).succeeded);
        Assert.Equal("Renamed", restored.name);
        Assert.False(restored.activeSelf);
        Assert.Equal(SceneEditStatus.Conflict, edits.Query(rename).refusal?.status);
        var staleActivation = new SceneEditBatch(beforeRename);
        staleActivation.SetMetadata(tag: "Changed");
        staleActivation.SetEnabled(false);
        Assert.Equal(SceneEditStatus.Conflict, (await edits.SubmitAsync(staleActivation)).status);
        Assert.Equal("Lamp", restored.tag);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal("Initialized Child", restored.name);
        Assert.True(restored.activeSelf);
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
        using (EditorProductSession first = EditorProductSession.Open(CreateOptions(), firstResources))
        {
            Assert.Throws<TimeoutException>(() => EditorProductSession.Open(CreateOptions(), rejectedResources));
            retired = first.project;
            Assert.Equal(m_project, retired.projectDirectory);
        }
        Assert.Throws<ObjectDisposedException>(() => retired.Update());
        Assert.Throws<ObjectDisposedException>(() => retired.assets);
        using var reopenedResources = new LifetimeScope();
        using EditorProductSession reopened = EditorProductSession.Open(CreateOptions(), reopenedResources);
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
            () => EditorProductSession.Open(CreateOptions(), resources, new CancellationToken(true))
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
        bool deferReloadsToFrameBoundary = false,
        bool withExecutionWorker = false,
        string? audioRetirementLog = null
    ) => new()
    {
        projectDirectory = projectDirectory ?? m_project,
        dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet"),
        executionWorker = withExecutionWorker
                          ? ProjectWorkerHost.CreateLaunch(
                              Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet"),
                              audioRetirementLog
                          )
                          : null,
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
        Func<EditorProductSession, LifetimeScope, object[]>? compose = null,
        bool withRendering = false,
        bool withScripting = false
    ) {
        var resources = new LifetimeScope();
        var productResources = new LifetimeScope();
        EditorProductSession product;
        try
        {
            product = resources.Own(EditorProductSession.Open(options, productResources));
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
            object[] services = compose?.Invoke(product, resources) ?? [];
            List<EditorModuleRegistration> modules =
            [
                ..SceneModuleRegistrations.modules,
                ..ProjectTests.ProjectTestsModuleRegistrations.modules,
                EditorModuleRegistration.Create(static () => new Assets.AssetEditingModule()),
                EditorModuleRegistration.Create(static () => new Assets.AssetImportSettingsEdits()),
                EditorModuleRegistration.Create(static () => new Settings.ProjectSettingsEditor()),
                EditorModuleRegistration.Create(static () => new Graph.GraphEditorModule()),
                EditorModuleRegistration.Create(static () => new Shaders.ShaderGraphDefinitions()),
                EditorModuleRegistration.Create(static () => new Shaders.ShaderPreviewProviders()),
                EditorModuleRegistration.Create(static () => new Shaders.ShaderDocuments()),
                EditorModuleRegistration.Create(static () => new Shaders.ShaderFunctionDocuments()),
                EditorModuleRegistration.Create(static () => new Shaders.MaterialDocuments()),
                EditorModuleRegistration.Create(static () => new Rendering.PipelineDocuments())
            ];
            if (withRendering)
            {
                modules.Add(EditorModuleRegistration.Create(static () => new Rendering.EditorRenderingModule()));
            }
            if (services.OfType<Build.BuildSettingsStore>().Any())
            {
                modules.Add(EditorModuleRegistration.Create(static () => new Exporting.BuildSettingsEdits()));
            }
            if (services.OfType<EditorPreviewOptions>().Any()) modules.Add(PlayModeModuleRegistrations.preview);
            bool withPlay = services.OfType<EditorPlayModeLoop>().Any();
            if (withScripting || withPlay)
            {
                modules.AddRange(Inno.Editor.Scripting.ScriptingModuleRegistrations.modules);
            }
            if (withPlay)
            {
                modules.Add(PlayModeModuleRegistrations.play);
                if (services.OfType<Diagnostics.IEditorConsole>().Any())
                {
                    modules.AddRange(ApplicationModuleRegistrations.modules);
                }
            }
            EditorInteractionRuntime runtime = resources.Own(
                product.CreateInteractionRuntime(
                    [..services, new SceneDocumentStore(), new Graph.GraphDocumentStore()],
                    modules
                )
            );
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

        internal TElement AddElement<TElement>(
            EngineObject owner,
            string action
        ) where TElement : EngineObject
        {
            EditorActionRequest request = interactions.CreateRequest(
                action,
                product.engine.types.GetTypeRef(typeof(TElement)),
                [EditorObjectReference.Capture(owner)]
            );
            EditorActionResult result = interactions.Execute(request);
            Assert.True(result.succeeded, result.message);
            return Assert.IsType<TElement>(identities.Get<TElement>(Assert.Single(result.objects).persistentID));
        }

        internal GameObject CreateObject(EngineObject destination)
        {
            var request = new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(destination)]);
            EditorActionResult result = interactions.Execute(request);
            Assert.True(result.succeeded, result.message);
            return Assert.IsType<GameObject>(identities.Get<GameObject>(Assert.Single(result.objects).persistentID));
        }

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
