using System;
using System.IO;
using System.Threading;
using Inno.Adapter.Input;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Storage;
using Inno.Audio.Runtime;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Hosting;
using Inno.Editor.PlayMode;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;

namespace InnoEngine.Editor.Cli;

internal static class Program
{
    private static int Main(string[] arguments)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (
            _,
            options
        ) =>
        {
            options.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput());
            using var routing = new EditorViewportInputs(static _ => null);
            using var gameInput = new EventInputSource(0);
            using IDisposable gameView = routing.Register(
                EditorViewportInputs.C_GAME_VIEW,
                gameInput.ProcessEvent,
                () => gameInput.textInputRequest
            );
            return EditorCliApplication.Run(
                arguments,
                request => CreateHostOptions(request, routing, gameInput),
                input,
                Console.Out,
                Console.Error,
                cancellation.Token
            );
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    private static EditorHostOptions CreateHostOptions(
        EditorCliHostRequest request,
        EditorViewportInputs routing,
        EventInputSource gameInput
    ) => new()
    {
        projectDirectory = request.projectDirectory,
        dotnetHost = request.dotnetHost,
        automationDiscoveryDirectory = request.discoveryDirectory,
        previews = new EditorPreviewOptions
        {
            inputs = routing,
            createSubsystems = (
                session,
                resources,
                viewportID
            ) =>
            {
                EventInputSource input = resources.Own(new EventInputSource(0));
                _ = resources.Own(routing.Register(viewportID, input.ProcessEvent, () => input.textInputRequest));
                return
                [
                    RuntimeSubsystemBinding.For<InputRuntime>(
                        _ => new InputRuntime(input.CreateBackend(), session.identities, session.events)
                    ),
                    RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage()))
                ];
            }
        },
        playMode = new EditorPlayModeHostOptions
        {
            createAudioDevice = static () => new MutedAudioDevice(),
            createSubsystems = (
                session,
                audio
            ) =>
            [
                RuntimeSubsystemBinding.For<InputRuntime>(
                    _ => new InputRuntime(gameInput.CreateBackend(), session.identities, session.events)
                ),
                RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage())),
                audio
            ]
        },
        keyboard = OperatingSystem.IsMacOS()
                   ? new EditorKeyboardPolicy(KeyModifier.Super, "Cmd")
                   : new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
        createEngineHost = static () => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(Program).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build(),
        createScriptModuleSource = deployment => new DotNetModuleSource
        {
            artifactRootDirectory = Path.Combine(request.projectDirectory, "Library", "Assemblies"),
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
}
