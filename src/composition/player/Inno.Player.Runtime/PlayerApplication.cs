using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Content;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Platform;
using Inno.Runtime;
using Inno.Shell;
using Inno.Storage;

namespace Inno.Player.Runtime;

/// <summary>
/// Owns the common Player startup, frame execution and verified resource retirement.
/// </summary>
public sealed class PlayerApplication
{
    /// <summary>
    /// Runs a frozen game deployment using explicitly supplied host services.
    /// </summary>
    /// <param name="options">
    /// The prepared content and platform service composition.
    /// </param>
    /// <param name="cancellationToken">
    /// Requests termination of frame scheduling.
    /// </param>
    /// <returns>
    /// Zero after orderly shutdown; startup, execution and retirement failures propagate.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Options or a required host service is null.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Frame scheduling was canceled.
    /// </exception>
    /// <exception cref="System.IO.InvalidDataException">
    /// Deployment metadata, linked code, or the prepared content identity is inconsistent.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A host factory does not provide its required product, or runtime startup or retirement fails.
    /// </exception>
    /// <remarks>
    /// Hosts must preserve their owner thread across asynchronous startup and frame callbacks using
    /// their synchronization context. A blocking host can use OwnerThreadExecution.Run.
    /// </remarks>
    public async Task<int> RunAsync(
        PlayerLaunchOptions options,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.modules);
        ArgumentNullException.ThrowIfNull(options.types);
        ArgumentNullException.ThrowIfNull(options.serializationMetadata);
        ArgumentNullException.ThrowIfNull(options.adapters);
        ArgumentNullException.ThrowIfNull(options.moduleActivator);
        ArgumentNullException.ThrowIfNull(options.frameDriver);
        ArgumentNullException.ThrowIfNull(options.contentSource);
        ArgumentNullException.ThrowIfNull(options.createStorage);
        cancellationToken.ThrowIfCancellationRequested();
        using GamePlayerHost host = await CreateHostAsync(options, cancellationToken);
        return await host.RunGameAsync(options.frameDriver, options.smokeFrameLimit, cancellationToken);
    }

    private async Task<GamePlayerHost> CreateHostAsync(
        PlayerLaunchOptions options,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(options);
        EngineHost engine = new EngineHostBuilder()
            .UseMetadataSources(options.modules, options.types, options.serializationMetadata)
            .UseLogDelivery(options.logDeliveryMode)
            .Build();
        GamePlayerHost? host = null;
        IRuntimeContentStore? content = null;
        try
        {
            PlayerContentMetadata metadata = await options.contentSource.ReadMetadataAsync(cancellationToken);
            using SerializationGeneration serialization = engine.serialization.CaptureGeneration();
            GameRuntimeManifest manifest = RuntimeManifestEnvelope.Decode(metadata.manifest.Span, serialization);
            RuntimeContentCatalog catalog = serialization.Deserialize<RuntimeContentCatalog>(metadata.catalog.Span);
            catalog.Validate();
            if (catalog.runtimeAssemblyCount != manifest.modules.Sum(static module => module.assemblies.Length))
            {
                throw new InvalidDataException("The content catalog and runtime manifest have different code closures.");
            }
            ActivateRuntimeModules(
                options.moduleActivator,
                engine.modules,
                GameCodeDeployment.FromManifest(manifest.modules)
            );
            var pack = new ContentPackDescriptor(catalog.contentHash, catalog.packFileName);
            content = await options.contentSource.PrepareAsync(
                pack,
                new StorageScope(manifest.applicationId),
                serialization,
                cancellationToken
            );
            if (content is null)
            {
                throw new InvalidOperationException("The Player content source returned no prepared store.");
            }
            if (content.descriptor != pack)
            {
                throw new InvalidDataException("The prepared Player content store differs from the selected deployment pack.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            host = new GamePlayerHost(
                options.adapters,
                new ShellOptions
                {
                    adapters = options.adapterSelection,
                    window = new PlatformWindowOptions
                    {
                        title = manifest.productName,
                        width = manifest.windowWidth,
                        height = manifest.windowHeight,
                        resizable = true,
                        highPixelDensity = true,
                        visible = options.windowVisible
                    },
                    preferredGraphicsApi = options.graphicsApi,
                    verticalSync = true,
                    sRgbBackbuffer = true,
                    forceSingleThreadedRendering = options.renderOnCallingThread,
                    suspendWhenHidden = options.windowVisible
                },
                engine,
                options,
                content
            );
            content = null;
            host.InitializeRuntime(manifest, options);
            return host;
        }
        catch
        {
            if (host is not null)
            {
                host.Dispose();
            }
            else
            {
                try
                {
                    content?.Dispose();
                }
                finally
                {
                    engine.Dispose();
                }
            }
            throw;
        }
    }

    private void ActivateRuntimeModules(
        IPlayerModuleActivator activator,
        ModuleHost modules,
        GameCodeDeployment deployment
    ) {
        ArgumentNullException.ThrowIfNull(activator);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(deployment);
        activator.Activate(modules, deployment);
        string[] activeNames = modules.modules.Select(static module => module.moduleName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expectedNames = deployment.modules.Select(static module => module.name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!activeNames.SequenceEqual(expectedNames, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The frozen runtime code generation was not activated completely.");
        }
    }
}
