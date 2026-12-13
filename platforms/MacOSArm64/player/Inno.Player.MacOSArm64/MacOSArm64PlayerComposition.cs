using System;
using System.IO;
using Inno.Adapter;
using Inno.Adapter.Default;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Rendering;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Adapter.Storage;
using Inno.Adapter.Storage.FileSystem;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Integration.MacOSArm64.Bgfx.Runtime;
using Inno.Integration.MacOSArm64.Sdl3;
using Inno.Platform.MacOSArm64;
using Inno.Player.Runtime;
using Inno.Rendering;
using Inno.Runtime;
using Inno.Shell;
using Inno.Storage;

namespace Inno.Player.MacOSArm64;

internal sealed class MacOSArm64PlayerComposition
{
    private readonly MacOSArm64ApplicationLocations m_locations = new();

    internal int Run(string[] arguments)
    {
        var ownerThread = new OwnerThreadExecution();
        try
        {
            PlayerCommandLineOptions command = PlayerCommandLineOptions.Parse(arguments);
            string dataRoot = m_locations.userDataRoot;
            var storage = new StorageBackendCatalog([new FileSystemStorageBackendProvider(dataRoot)]);
            var adapterCatalog = new DefaultAdapterCatalog(new DefaultAdapterCatalogOptions
            {
                platform = new PlatformBackendCatalog([
                    new Sdl3PlatformBackendProvider(new MacOSArm64Sdl3HostIntegration())
                ]),
                storage = storage,
                rendering = new RenderingBackendCatalog([
                    new BgfxRenderingBackendProvider(new MacOSArm64BgfxSurfaceIntegration())
                ])
            });
            return ownerThread.Run(() => new PlayerApplication().RunAsync(new PlayerLaunchOptions
            {
                modules = Generated.PlayerMetadataComposition.CreateModules(),
                types = Generated.PlayerMetadataComposition.CreateTypes(),
                serializationMetadata = Generated.PlayerMetadataComposition.CreateSerialization(),
                adapters = adapterCatalog,
                adapterSelection = new StandardAdapterSelection().Create(StorageBackendID.fileSystem),
                contentSource = new MacOSArm64PlayerContentSource(
                    MacOSArm64ApplicationLocations.GetPlayerContentDirectory(AppContext.BaseDirectory),
                    dataRoot
                ),
                createStorage = manifest => new FileSystemApplicationStorage(
                    Path.Combine(ResolveDataRoot(dataRoot, manifest), "Storage")
                ),
                createLogSink = (
                    manifest,
                    sessionID
                ) => new FileLogSink(Path.Combine(ResolveDataRoot(dataRoot, manifest), "Logs", sessionID.ToString())),
                moduleActivator = Generated.PlayerMetadataComposition.CreateActivator(),
                frameDriver = new PollingShellFrameDriver(),
                consoleColors = true,
                graphicsApi = command.graphicsApi,
                windowVisible = command.windowVisible,
                smokeFrameLimit = command.smokeFrameLimit
            }));
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static string ResolveDataRoot(
        string root,
        GameRuntimeManifest manifest
    ) => Path.Combine(root, manifest.persistentDataPath.Length == 0 ? manifest.applicationId : manifest.persistentDataPath);
}
