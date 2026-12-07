using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests : IDisposable
{
    private readonly string m_project = Path.Combine(Path.GetTempPath(), "InnoAutomationTests", Guid.NewGuid().ToString("N"));
    private readonly Guid m_session = Guid.NewGuid();

    [Fact]
    public void MinimalProtocolRequestRetainsDeclaredDefaultsWhenBindingIdentities()
    {
        EditorAutomationRequest request = EditorAutomationProtocol.ReadRequest("{\"operation\":\"actions\"}"u8);
        Assert.Equal(EditorAutomationProtocol.C_PROTOCOL_VERSION, request.protocolVersion);
        Assert.Equal(100, request.count);
        Assert.Equal("editor/global", request.area);
        EditorAutomationRequest bound = request with { sessionID = m_session, requestID = Guid.NewGuid() };
        Assert.Equal(EditorAutomationProtocol.C_PROTOCOL_VERSION, bound.protocolVersion);
        Assert.Equal("actions", bound.operation);
        Assert.NotEqual(Guid.Empty, bound.requestID);
        Assert.Equal(m_session, bound.sessionID);
    }

    [Fact]
    public void DispatcherRejectsProtocolVersionOne()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        EditorAutomationResponse response = dispatcher.Dispatch(Request("actions") with { protocolVersion = 1 });
        Assert.Equal("InvalidRequest", response.status);
        Assert.Contains("protocol version", response.message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisposingAClientCancelsItsEditWhileOtherClientsCanOnlyRead()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources, out EditorProductSession product);
        using var first = new EditorAutomationDispatcher(m_session, host.interactions);
        using var other = new EditorAutomationDispatcher(m_session, host.interactions);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorAutomationTarget address = EditorAutomationTarget.Capture(EditorObjectReference.Capture(scene), m_session);
        Guid operation = first.Dispatch(Request("begin", name: "Disconnect rollback")).data!.Value.GetProperty("operationID").GetGuid();
        var update = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "execute",
            operationID = operation,
            action = SceneActionIDs.C_CREATE_GAME_OBJECT,
            targets = [address]
        };
        Assert.Equal("Succeeded", first.Dispatch(update).status);
        Assert.Single(scene.GetObjects());
        var competing = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = SceneActionIDs.C_CREATE_GAME_OBJECT,
            targets = [address]
        };
        Assert.Equal("Conflict", other.Dispatch(competing).status);
        var query = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "query",
            query = "scene/objects",
            targets = [address]
        };
        Assert.Equal(1, other.Dispatch(query).data!.Value.GetArrayLength());
        first.Dispose();
        Assert.Empty(scene.GetObjects());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.Equal("Succeeded", other.Dispatch(competing).status);
        Assert.Single(scene.GetObjects());
    }

    [Fact]
    public void ProtocolRejectsUnknownRepeatedNullAndOversizedFields()
    {
        string[] invalid =
        [
            "{\"unknown\":true}",
            "{\"operation\":\"query\",\"operation\":\"execute\"}",
            "{\"targets\":null}",
            "{\"operation\":null}",
            "null"
        ];
        foreach (string json in invalid)
        {
            Assert.Throws<JsonException>(() => EditorAutomationProtocol.ReadRequest(Encoding.UTF8.GetBytes(json)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(
            () => EditorAutomationProtocol.ReadRequest(new byte[EditorAutomationProtocol.C_MAX_MESSAGE_BYTES + 1])
        );
    }

    [Fact]
    public void TransportBatchUsesSharedHistoryAndPreservesObjectIdentity()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources, out EditorProductSession product);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorActionDescriptor rename = Assert.Single(host.interactions.Describe(SceneActionIDs.C_RENAME));
        var batch = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "batch",
            name = "Create named object",
            steps =
            [
                new EditorAutomationRequest
                {
                    operation = "execute",
                    name = "created",
                    action = SceneActionIDs.C_CREATE_GAME_OBJECT,
                    targets = [EditorAutomationTarget.Capture(EditorObjectReference.Capture(scene), m_session)]
                },
                new EditorAutomationRequest
                {
                    operation = "execute",
                    name = "renamed",
                    action = rename.action,
                    argumentContract = rename.argumentContract,
                    arguments = JsonSerializer.SerializeToElement("From automation"),
                    targets = [new EditorAutomationTarget { result = "created" }]
                }
            ]
        };
        EditorAutomationRequest copied = EditorAutomationProtocol.ReadRequest(EditorAutomationProtocol.WriteRequest(batch));
        EditorAutomationResponse response = dispatcher.Dispatch(copied);
        Assert.Equal("Succeeded", response.status);
        EditorAutomationResponse decoded = EditorAutomationProtocol.ReadResponse(EditorAutomationProtocol.WriteResponse(response));
        Assert.Equal(batch.requestID, decoded.requestID);
        Assert.True(decoded.data!.Value.TryGetProperty("created", out _));
        GameObject target = Assert.Single(scene.GetObjects());
        Guid identity = target.identity.persistentID;
        Assert.Equal("From automation", target.name);
        Assert.Equal(1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Empty(scene.GetObjects());
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal(identity, Assert.Single(scene.GetObjects()).identity.persistentID);
        Assert.Equal("From automation", Assert.Single(scene.GetObjects()).name);
    }

    [Fact]
    public void BatchRejectsIrreversibleStepsBeforeCreatingAnything()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources, out EditorProductSession product);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorActionDescriptor save = Assert.Single(host.interactions.Describe(EditorDocumentActionIDs.C_SAVE));
        var request = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "batch",
            name = "Rejected batch",
            steps =
            [
                new EditorAutomationRequest
                {
                    operation = "execute",
                    name = "created",
                    action = SceneActionIDs.C_CREATE_GAME_OBJECT,
                    targets = [EditorAutomationTarget.Capture(EditorObjectReference.Capture(scene), m_session)]
                },
                new EditorAutomationRequest
                {
                    operation = "execute",
                    name = "saved",
                    action = save.action,
                    argumentContract = save.argumentContract,
                    arguments = JsonSerializer.SerializeToElement(Guid.NewGuid())
                }
            ]
        };
        Assert.Equal("Unavailable", dispatcher.Dispatch(request).status);
        Assert.Empty(scene.GetObjects());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void InvalidUpdateRollsBackOwnedEditsAndSessionMismatchCannotDispatch()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources, out EditorProductSession product);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        Assert.Equal("InvalidArguments", dispatcher.Dispatch(Request("actions") with { operation = null! }).status);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorAutomationResponse begun = dispatcher.Dispatch(Request("begin", name: "Canceled edit"));
        Guid operation = begun.data!.Value.GetProperty("operationID").GetGuid();
        var create = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "execute",
            operationID = operation,
            action = SceneActionIDs.C_CREATE_GAME_OBJECT,
            targets = [EditorAutomationTarget.Capture(EditorObjectReference.Capture(scene), m_session)]
        };
        Assert.Equal("Succeeded", dispatcher.Dispatch(create).status);
        Assert.Single(scene.GetObjects());
        var invalid = new EditorAutomationRequest
        {
            sessionID = m_session,
            requestID = Guid.NewGuid(),
            operation = "execute",
            operationID = operation,
            action = SceneActionIDs.C_CREATE_GAME_OBJECT,
            targets =
            [
                new EditorAutomationTarget
                {
                    sessionID = m_session,
                    domain = int.MaxValue,
                    runtimeID = 1,
                    persistentID = Guid.NewGuid()
                }
            ]
        };
        Assert.Equal("InvalidArguments", dispatcher.Dispatch(invalid).status);
        Assert.Empty(scene.GetObjects());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        var foreign = new EditorAutomationRequest
        {
            sessionID = Guid.NewGuid(),
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = SceneActionIDs.C_CREATE_SCENE
        };
        Assert.Equal("InvalidRequest", dispatcher.Dispatch(foreign).status);
        Assert.Single(product.scenes.loadedScenes);
        Assert.Equal("Succeeded", dispatcher.Dispatch(Request("actions")).status);
        Assert.Equal("Succeeded", dispatcher.Dispatch(Request("query", query: "scene/scenes")).status);
    }

    [Fact]
    public void ExplicitAddressFromAnotherSessionCannotBeReboundToThisSession()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources, out EditorProductSession product);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        GameScene scene = product.scenes.LoadNewSceneAdditive();
        EditorAutomationTarget foreignAddress = EditorAutomationTarget.Capture(
            EditorObjectReference.Capture(scene),
            Guid.NewGuid()
        );

        EditorAutomationResponse response = dispatcher.Dispatch(
            Request("execute") with
            {
                action = SceneActionIDs.C_CREATE_GAME_OBJECT,
                targets = [foreignAddress]
            }
        );

        Assert.Equal("InvalidArguments", response.status);
        Assert.Empty(scene.GetObjects());
    }

    public void Dispose()
    {
        if (Directory.Exists(m_project))
        {
            Directory.Delete(m_project, recursive: true);
        }
    }

    private EditorAutomationRequest Request(
        string operation,
        string name = "",
        string query = ""
    ) => new()
    {
        sessionID = m_session,
        requestID = Guid.NewGuid(),
        operation = operation,
        name = name,
        query = query
    };

    private EditorInteractionRuntime OpenInteractions(LifetimeScope resources) => OpenInteractions(resources, out _);

    private EditorInteractionRuntime OpenInteractions(
        LifetimeScope resources,
        out EditorProductSession product
    ) {
        product = OpenProduct(resources);
        return StartInteractions(resources, product);
    }

    private EditorProductSession OpenProduct(LifetimeScope resources)
    {
        var productResources = new LifetimeScope();
        _ = resources.Own(productResources);
        return resources.Own(
            EditorProductSession.Open(
                new EditorHostOptions
                {
                    projectDirectory = m_project,
                    dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                    keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
                    createEngineHost = static () => new EngineHostBuilder().UseMetadataSources(
                        new DotNetAssemblyCatalogSource(typeof(AutomationTests).Assembly),
                        new ReflectionTypeCatalogSource(),
                        new ReflectionSerializationMetadataSource()
                    ).Build(),
                    createScriptModuleSource = deployment => new DotNetModuleSource
                    {
                        artifactRootDirectory = Path.Combine(m_project, "Library", "Assemblies"),
                        moduleName = deployment.moduleName,
                        mainAssemblyPath = deployment.mainAssemblyPath,
                        domain = deployment.domain,
                        scope = deployment.scope,
                        preloadAssemblyPaths = deployment.preloadAssemblyPaths,
                        managedDependencyNames = deployment.managedDependencyNames,
                        upstreamModuleNames = deployment.upstreamModuleNames,
                        assemblyScopes = deployment.assemblyScopes,
                        collectible = true
                    }
                },
                productResources
            )
        );
    }

    private static EditorInteractionRuntime StartInteractions(
        LifetimeScope resources,
        EditorProductSession product,
        params object[] services
    ) {
        EditorInteractionRuntime runtime = resources.Own(product.CreateInteractionRuntime(services));
        runtime.Start();
        return runtime;
    }
}
