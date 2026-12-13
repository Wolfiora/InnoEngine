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
using Inno.Shell;

namespace Inno.Editor.WindowsX64;

/// <summary>
/// Composes the Windows Editor from explicit platform integrations and shared product hosting.
/// </summary>
public static class WindowsX64EditorComposition
{
    /// <summary>
    /// Gets the host-owned presentation contracts shared by authoring and worker modules.
    /// </summary>
    public static IReadOnlyList<Assembly> editorSharedAssemblies => AvaloniaScriptPresentationCompiler.hostAssemblies;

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
    public static int Run(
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
                return new AvaloniaEditorDesktop().Run(arguments, StartProjectAsync, showTemplateStatusIcon: false, cancellationToken);
            }

            var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var desktop = new Thread(() =>
            {
                try
                {
                    result.SetResult(
                        new AvaloniaEditorDesktop().Run(arguments, StartProjectAsync, showTemplateStatusIcon: false, cancellationToken)
                    );
                }
                catch (Exception exception)
                {
                    result.SetException(exception);
                }
            });
            desktop.SetApartmentState(ApartmentState.STA);
            desktop.Start();
            desktop.Join();
            return result.Task.GetAwaiter().GetResult();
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

    private static Task<int> RunProjectAsync(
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
        _ = WindowsX64ApplicationLocations.userDataRoot;
        string project = Path.GetFullPath(command.projectDirectory);
        string persistentRoot = Path.Combine(project, "Library", "PersistentData");
        IAuthoringAdapterCatalog adapters = CreateAdapterCatalog(persistentRoot);
        BuildCompositionContext buildContext = StandardBuildEnvironment.Capture(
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
                adapters = StandardAdapterSelection.Create(StorageBackendID.fileSystem) with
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
            frameDriver = new ScheduledShellFrameDriver(
                token => new ValueTask(Task.Delay(TimeSpan.FromMilliseconds(16), token))
            ),
            distribution = StandardBuildDistribution.Create(buildContext).build,
            buildContext = buildContext,
            presentationCompiler = presentationCompiler,
            supportPackRoot = Path.Combine(
                Path.GetDirectoryName(typeof(WindowsX64EditorComposition).Assembly.Location)!,
                "SupportPacks"
            ),
            createEngineHost = CreateEngineHost,
            createScriptModuleSource = deployment => CreateScriptModuleSource(project, deployment),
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
        return EditorApplication.RunAsync(launch, cancellationToken);
    }

    private static IAuthoringAdapterCatalog CreateAdapterCatalog(string persistentRoot)
        => new DefaultAuthoringAdapterCatalog(
            new DefaultAdapterCatalogOptions
            {
                platform = new PlatformBackendCatalog(
                    [new AvaloniaPlatformProvider(_ => WindowsX64EditorRenderWindow.Create(), useWindowIcon: true)]
                ),
                rendering = new RenderingBackendCatalog([new BgfxRenderingBackendProvider(new WindowsX64BgfxSurfaceIntegration())]),
                storage = new StorageBackendCatalog([new FileSystemStorageBackendProvider(persistentRoot)])
            },
            [new BgfxAuthoringProvider(WindowsX64BgfxIntegration.shaderProfile)],
            [
                new AvaloniaPresentationProvider(
                    static device => ((BgfxDevice)device).DescribeTexture,
                    static device => descriptor => new WindowsX64EditorSharedImage((BgfxDevice)device, descriptor),
                    static device => ((BgfxDevice)device).FlushExternalTextureRetirements()
                )
            ]
        );

    private static IModuleSource CreateScriptModuleSource(
        string project,
        ScriptModuleDeployment deployment
    ) => new DotNetModuleSource
    {
        artifactRootDirectory = Path.Combine(project, "Library", "Assemblies"),
        moduleName = deployment.moduleName,
        mainAssemblyPath = deployment.mainAssemblyPath,
        domain = deployment.domain,
        scope = deployment.scope,
        preloadAssemblyPaths = deployment.preloadAssemblyPaths,
        managedDependencyNames = deployment.managedDependencyNames,
        upstreamModuleNames = deployment.upstreamModuleNames,
        assemblyScopes = deployment.assemblyScopes,
        editorSharedAssemblies = editorSharedAssemblies,
        collectible = true
    };
}
