using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter;
using Inno.Adapter.Authoring.Default;
using Inno.Adapter.Default;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Adapter.Storage;
using Inno.Adapter.Storage.FileSystem;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Interactive;
using Inno.Integration.WindowsX64.Bgfx.Runtime;
using Inno.Integration.WindowsX64.Sdl3;
using Inno.Shell;

namespace Inno.Editor.Interactive.Tests;

public sealed class EditorApplicationTests
{
    [Fact]
    public async Task CancellationBeforeStartupDoesNotCreateProjectOrAcquireProductResources()
    {
        EditorLaunchOptions options = CreateOptions();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EditorApplication().RunAsync(options, cancellation.Token));
        Assert.False(Directory.Exists(options.projectDirectory));
    }

    [Fact]
    public async Task MissingBackendSelectionFailsBeforeProjectIOOrNativeInitialization()
    {
        EditorLaunchOptions options = CreateOptions(selection: new AdapterSelection());

        await Assert.ThrowsAsync<NotSupportedException>(() => new EditorApplication().RunAsync(options));
        Assert.False(Directory.Exists(options.projectDirectory));
    }

    [Fact]
    public async Task UnregisteredDefaultTargetIsRejectedBeforeProductOwnershipBegins()
    {
        EditorLaunchOptions options = CreateOptions(target: new BuildTargetID("fixture-unregistered"));

        await Assert.ThrowsAsync<ArgumentException>(() => new EditorApplication().RunAsync(options));
        Assert.False(Directory.Exists(options.projectDirectory));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task InvalidFrameLimitDoesNotCreateProject(int limit)
    {
        EditorLaunchOptions options = CreateOptions(frameLimit: limit);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new EditorApplication().RunAsync(options));
        Assert.False(Directory.Exists(options.projectDirectory));
    }

    [Fact]
    public async Task MissingKeyboardPolicyCannotSilentlyUseTheExecutingOperatingSystem()
    {
        EditorLaunchOptions options = CreateOptions(keyboard: false);

        await Assert.ThrowsAsync<ArgumentNullException>(() => new EditorApplication().RunAsync(options));
        Assert.False(Directory.Exists(options.projectDirectory));
    }

    private static EditorLaunchOptions CreateOptions(
        AdapterSelection? selection = null,
        BuildTargetID? target = null,
        int? frameLimit = null,
        bool keyboard = true
    ) {
        var standardBuildDistributionFactory = new StandardBuildDistribution.Factory();
        string project = Path.Combine(Path.GetTempPath(), "InnoHostingContract", Guid.NewGuid().ToString("N"));
        var build = new BuildCompositionContext(
            "dotnet",
            AppContext.BaseDirectory,
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        StandardBuildDistribution standard = standardBuildDistributionFactory.Create(build);
        var adapters = new DefaultAuthoringAdapterCatalog(
            new DefaultAdapterCatalogOptions
            {
                platform = new PlatformBackendCatalog(
                    [new Sdl3PlatformBackendProvider(new WindowsX64Sdl3HostIntegration())]
                ),
                rendering = new RenderingBackendCatalog(
                    [new BgfxRenderingBackendProvider(new WindowsX64BgfxSurfaceIntegration())]
                ),
                storage = new StorageBackendCatalog([new FileSystemStorageBackendProvider(Path.Combine(project, "Data"))])
            },
            [new BgfxAuthoringProvider(standard.ResolveShaderTarget(new BuildTargetID("windows-x64")))],
            [new PreflightPresentationProvider()]
        );
        return new EditorLaunchOptions
        {
            projectDirectory = project,
            automationDiscoveryDirectory = Path.Combine(project, "Endpoints"),
            keyboard = keyboard ? new EditorKeyboardPolicy(KeyModifier.Control, "Super") : null!,
            adapterCatalog = adapters,
            shell = new ShellOptions
            {
                adapters = selection ?? new StandardAdapterSelection().Create(new StorageBackendID(StorageBackendID.FILE_SYSTEM))
            },
            presentation = PreflightPresentationProvider.BACKEND_ID,
            createPresentation = (
                _,
                _
            ) => throw new InvalidOperationException("Preflight must not acquire a presentation."),
            frameDriver = new PollingShellFrameDriver(),
            distribution = standard.build,
            defaultBuildTarget = target ?? new BuildTargetID("windows-x64"),
            buildContext = build,
            supportPackRoot = Path.Combine(project, "SupportPacks"),
            createEngineHost = () => throw new InvalidOperationException("Preflight must not acquire an engine."),
            smokeFrameLimit = frameLimit
        };
    }

    private sealed class PreflightPresentationProvider() : PresentationBackendProvider(BACKEND_ID)
    {
        internal static readonly PresentationBackendID BACKEND_ID = new("tests.presentation");

        public override IPresentationContext CreateContext(PresentationBackendOptions options)
            => throw new InvalidOperationException("Preflight must not acquire a presentation context.");
    }
}
