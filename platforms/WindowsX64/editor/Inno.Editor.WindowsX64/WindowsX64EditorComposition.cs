using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Authoring.Default;
using Inno.Adapter.Default;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Platform;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Storage;
using Inno.Adapter.Storage.FileSystem;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Build.WindowsX64;
using Inno.Core.Input;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Editor.Application;
using Inno.Editor.Automation;
using Inno.Editor.Avalonia;
using Inno.Editor.Core;
using Inno.Editor.Interactive;
using Inno.Extensibility.Modules;
using Inno.Integration.WindowsX64.Bgfx;
using Inno.Integration.WindowsX64.Bgfx.Runtime;
using Inno.Platform;
using Inno.Platform.WindowsX64;
using Inno.Rendering;
using Inno.Runtime;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Shell;

namespace Inno.Editor.WindowsX64;

/// <summary>
/// Composes the Windows Editor from explicit platform integrations and shared product hosting.
/// </summary>
public sealed class WindowsX64EditorComposition
{
    private readonly WindowsX64BgfxIntegration m_bgfx = new();
    private readonly WindowsX64ApplicationLocations m_locations = new();
    private readonly StandardBuildEnvironment m_standardBuildEnvironment = new();
    private readonly AvaloniaEditorDesktop m_desktop = new();

    /// <summary>
    /// Gets the host-owned presentation contracts shared by authoring and worker modules.
    /// </summary>
    public static IReadOnlyList<Assembly> editorSharedAssemblies => AvaloniaScriptPresentationCompiler.hostAssemblies;

    /// <summary>
    /// Runs the Editor on a Windows STA dispatcher. Omitting the project opens a folder dialog.
    /// </summary>
    /// <param name="arguments">
    /// An optional project directory and the shared Editor command-line options.
    /// </param>
    /// <param name="executionWorker">
    /// The matching Editor executable's private worker launch.
    /// </param>
    /// <param name="switchProject">
    /// Opens an independent Editor and completes when its project accepts owner-thread requests.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation or requests orderly shutdown of the shared Editor host.
    /// An open native folder dialog retains its callback owner until the user completes or closes it.
    /// </param>
    /// <returns>
    /// Zero on normal exit or dialog cancellation, two on cancellation or invalid arguments, or one on startup failure.
    /// </returns>
    public int Run(
        string[] arguments,
        EditorExecutionWorkerLaunch executionWorker,
        Func<string, CancellationToken, Task> switchProject,
        CancellationToken cancellationToken
    ) {
        try
        {
            ArgumentNullException.ThrowIfNull(arguments);
            ArgumentNullException.ThrowIfNull(executionWorker);
            ArgumentNullException.ThrowIfNull(switchProject);
            cancellationToken.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("The Windows Editor requires a Windows desktop.");
            }
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return AvaloniaEditorDesktop.Run(arguments, StartProjectAsync, showTemplateStatusIcon: false, cancellationToken);
            }

            int result = 0;
            DedicatedThreadLease desktop = JobResourceManager.instance.StartStaThread(
                "Inno.Editor.Desktop",
                () => result = AvaloniaEditorDesktop.Run(
                    arguments,
                    StartProjectAsync,
                    showTemplateStatusIcon: false,
                    cancellationToken
                )
            );
            desktop.Join(Timeout.InfiniteTimeSpan);
            return result;
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"[{DateTime.Now:O}] Unhandled exception:{Environment.NewLine}{exception}");
            return 1;
        }

        Task<int> StartProjectAsync(
            string[] projectArguments,
            CancellationToken cancellationToken
        ) => RunProjectAsync(projectArguments, switchProject, executionWorker, cancellationToken);
    }

    /// <summary>
    /// Creates an independent host rooted at the same platform deployment for both Editor roles.
    /// </summary>
    /// <returns>
    /// A host owned by the calling role.
    /// </returns>
    public static EngineHost CreateEngineHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(WindowsX64EditorComposition).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

    /// <summary>
    /// Creates a windowless Direct3D 11 device owned by the private Editor worker.
    /// </summary>
    /// <returns>
    /// The device and the corresponding layer composition programs.
    /// </returns>
    public static (IRenderDevice device, IRenderLayerCompositionProgramProvider programs) CreateExecutionRendering()
    {
        var backend = new BgfxRenderingBackendProvider(new WindowsX64BgfxSurfaceIntegration());
        IRenderLayerCompositionProgramProvider programs = backend.CreateCompositionProgramProvider();
        IRenderDevice device = backend.CreateDevice(new RenderingBackendOptions
        {
            preferredGraphicsApi = GraphicsApi.direct3D11,
            verticalSync = false,
            forceSingleThreaded = true
        });
        return (device, programs);
    }

    private Task<int> RunProjectAsync(
        string[] arguments,
        Func<string, CancellationToken, Task> switchProject,
        EditorExecutionWorkerLaunch executionWorker,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        EditorCommandLineOptions command = EditorCommandLineOptions.Parse(arguments);
        if (command.graphicsApi is { } graphicsApi && graphicsApi != GraphicsApi.direct3D11)
        {
            throw new ArgumentException("The Windows Avalonia Editor requires the Direct3D 11 renderer.");
        }
        _ = m_locations.userDataRoot;
        string project = Path.GetFullPath(command.projectDirectory);
        string persistentRoot = Path.Combine(project, "Library", "PersistentData");
        IAuthoringAdapterCatalog adapters = CreateAdapterCatalog(persistentRoot);
        BuildCompositionContext buildContext = m_standardBuildEnvironment.Capture(
            Path.GetDirectoryName(typeof(WindowsX64EditorComposition).Assembly.Location)!,
            WindowsX64BuildModule.target.id,
            nativeDependencies: command.nativeDependencies
        );
        var presentationCompiler = new AvaloniaScriptPresentationCompiler(buildContext.dotnetHost);
        var launch = new EditorLaunchOptions
        {
            defaultBuildTarget = WindowsX64BuildModule.target.id,
            projectDirectory = project,
            executionWorker = executionWorker,
            automationDiscoveryDirectory = EditorAutomationSessions.defaultDirectory,
            keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Ctrl"),
            adapterCatalog = adapters,
            shell = new ShellOptions
            {
                adapters = new StandardAdapterSelection().Create(StorageBackendID.fileSystem) with
                {
                    platform = AvaloniaPlatformProvider.backendID
                },
                window = new PlatformWindowOptions
                {
                    title = "InnoEngine Editor",
                    width = 1600,
                    height = 900,
                    visible = command.windowVisible,
                    resizable = true,
                    highPixelDensity = true
                },
                preferredGraphicsApi = GraphicsApi.direct3D11,
                // BGFX creates its D3D11 device with D3D11_CREATE_DEVICE_SINGLETHREADED.
                forceSingleThreadedRendering = true,
                sRgbBackbuffer = true
            },
            presentation = AvaloniaPresentationProvider.backendID,
            createPresentation = (
                presentation,
                createRuntime
            ) => AvaloniaEditorRuntime.Create(presentation, createRuntime, switchProject),
            frameDriver = new ScheduledShellFrameDriver(m_desktop.WaitForFrameAsync),
            distribution = StandardBuildDistribution.Create(buildContext).build,
            buildContext = buildContext,
            presentationCompiler = presentationCompiler,
            supportPackRoot = Path.Combine(
                Path.GetDirectoryName(typeof(WindowsX64EditorComposition).Assembly.Location)!,
                "SupportPacks"
            ),
            createEngineHost = CreateEngineHost,
            createSessionLogSink = (
                kind,
                session
            ) => new FileLogSink(
                Path.Combine(
                    persistentRoot,
                    kind == RuntimeSessionKind.Play ? "inno.editor.play" : "inno.editor",
                    "Logs",
                    session.ToString()
                )
            ),
            createHostLogSink = () => new ConsoleLogSink(useColors: true),
            smokeFrameLimit = command.smokeFrameLimit
        };
        return new EditorApplication().RunAsync(launch, cancellationToken);
    }

    private IAuthoringAdapterCatalog CreateAdapterCatalog(string persistentRoot)
        => new DefaultAuthoringAdapterCatalog(
            new DefaultAdapterCatalogOptions
            {
                platform = new PlatformBackendCatalog(
                    [new AvaloniaPlatformProvider(WindowsX64EditorRenderWindow.Create, useWindowIcon: true)]
                ),
                rendering = new RenderingBackendCatalog([new BgfxRenderingBackendProvider(new WindowsX64BgfxSurfaceIntegration())]),
                storage = new StorageBackendCatalog([new FileSystemStorageBackendProvider(persistentRoot)])
            },
            [new BgfxAuthoringProvider(m_bgfx.shaderProfile)],
            [
                new AvaloniaPresentationProvider(
                    static device => ((BgfxDevice)device).DescribeTexture,
                    static device => descriptor => new WindowsX64EditorSharedImage((BgfxDevice)device, descriptor),
                    static device => ((BgfxDevice)device).FlushExternalTextureRetirements(),
                    static viewportID => viewportID == ScriptExecutionViewports.GAME ? new WindowsX64GameSurface() : null
                )
            ]
        );

    /// <summary>
    /// Owns the native surface for one worker until its renderer has shut down.
    /// </summary>
    public sealed class ExecutionPresentation : IDisposable
    {
        private WindowsX64ExecutionSurface? m_surface;
        private bool m_disposed;

        /// <summary>
        /// Creates the interactive worker's primary renderer and one generation-owned surface.
        /// </summary>
        /// <param name="sessionID">
        /// The execution session of the containing Editor.
        /// </param>
        /// <param name="generation">
        /// The worker's unique generation in that session.
        /// </param>
        /// <param name="size">
        /// The initial requested drawable extent in physical pixels.
        /// </param>
        /// <returns>
        /// The selected renderer, programs and frame callbacks for the worker.
        /// </returns>
        public ExecutionPresentationDevice Create(
            Guid sessionID,
            long generation,
            (int width, int height) size
        ) {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_surface is not null)
            {
                throw new InvalidOperationException("A worker generation already has a presentation surface.");
            }
            var backend = new BgfxRenderingBackendProvider(new WindowsX64BgfxSurfaceIntegration());
            IRenderLayerCompositionProgramProvider programs = backend.CreateCompositionProgramProvider();
            var surface = new WindowsX64ExecutionSurface(sessionID, generation);
            try
            {
                surface.Prepare(size.width, size.height);
                BgfxDevice device = (BgfxDevice)backend.CreateDevice(new RenderingBackendOptions
                {
                    window = surface,
                    preferredGraphicsApi = GraphicsApi.direct3D11,
                    verticalSync = false,
                    forceSingleThreaded = true
                });
                m_surface = surface;
                return new ExecutionPresentationDevice(device, programs, Open);

                ExecutionPresentationOutput? Open(string viewportID)
                    => viewportID == ScriptExecutionViewports.GAME
                       ? new ExecutionPresentationOutput(surface.Prepare, Complete, null, static () => {})
                       : null;

                (bool published, ulong resourceEpoch, ulong sequence) Complete()
                {
                    surface.Complete(device);
                    return (true, 0, 0);
                }
            }
            catch
            {
                surface.Dispose();
                throw;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            m_surface?.Dispose();
            m_surface = null;
            m_disposed = true;
        }
    }
}
