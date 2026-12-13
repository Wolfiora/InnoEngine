using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter;
using Inno.Adapter.Audio;
using Inno.Adapter.Input;
using Inno.Adapter.Platform;
using Inno.Adapter.Rendering;
using Inno.Adapter.Storage;
using Inno.Adapter.Text;
using Inno.Adapter.UI;
using Inno.Audio;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Input;
using Inno.Platform;
using Inno.Rendering;
using Inno.Shell;
using Inno.Storage;
using Inno.Text;
using Inno.UI;

using ShellHost = Inno.Shell.Shell;

namespace Inno.Shell.Tests;

public sealed class ShellLifecycleTests
{
    [Fact]
    public async Task StoppedShellExcludesEveryDerivedTypeUntilDisposal()
    {
        var catalog = new TestCatalog();
        using var first = new TestShell(catalog, suspendWhenHidden: false);
        var otherCatalog = new TestCatalog();
        using var other = new OtherShell(otherCatalog);

        await first.RunAsync(new PollingShellFrameDriver(), smokeFrameLimit: 1);
        Assert.Equal(ShellState.Stopped, first.state);
        Assert.Throws<InvalidOperationException>(other.Initialize);
        Assert.Throws<InvalidOperationException>(() => new TestShell(otherCatalog, suspendWhenHidden: true));
        Assert.Equal(0, otherCatalog.applicationCount);

        first.Dispose();
        other.Initialize();
        Assert.Equal(ShellState.Ready, other.state);
        Assert.Equal(1, otherCatalog.applicationCount);
    }

    [Fact]
    public async Task ConcurrentStartupCannotAcquireOrReleaseTheInitializingShellsSlot()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var catalog = new TestCatalog
        {
            onCreateApplication = () =>
            {
                entered.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException();
                }
            }
        };
        Task startup = Task.Run(() =>
        {
            using var first = new TestShell(catalog, suspendWhenHidden: false);
            Assert.Equal(ShellState.Ready, first.state);
        });

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var contender = new TestCatalog();
            using (var rejected = new OtherShell(contender))
            {
                Assert.Throws<InvalidOperationException>(rejected.Initialize);
            }
            using var retry = new OtherShell(contender);
            Assert.Throws<InvalidOperationException>(retry.Initialize);
            Assert.Equal(0, contender.applicationCount);
        }
        finally
        {
            resume.Set();
            await startup;
        }
    }

    [Fact]
    public void PendingPlatformRetirementRetainsOwnershipAndRetriesOnlyTheRemainingResource()
    {
        var catalog = new TestCatalog();
        using var first = new TestShell(catalog, false);
        using var second = new OtherShell(new TestCatalog());
        catalog.application.pending = true;

        Assert.Throws<RetirementPendingException>(first.Dispose);
        Assert.Equal(ShellState.Faulted, first.state);
        Assert.Throws<InvalidOperationException>(second.Initialize);
        Assert.Equal(["render", "input", "window"], catalog.retired);

        catalog.application.pending = false;
        first.Dispose();
        Assert.Equal(["render", "input", "window", "platform"], catalog.retired);
        second.Initialize();
        first.Dispose();
        using var third = new OtherShell(new TestCatalog());
        Assert.Throws<InvalidOperationException>(third.Initialize);
    }

    [Fact]
    public void InitializationRejectsReentrantDisposalBeforeCreatingAnotherShell()
    {
        OtherShell? owner = null;
        var catalog = new TestCatalog
        {
            onCreateApplication = () => Assert.Throws<InvalidOperationException>(owner!.Dispose)
        };
        using var first = new OtherShell(catalog);
        owner = first;
        first.Initialize();
        using var second = new OtherShell(new TestCatalog());
        Assert.Throws<InvalidOperationException>(second.Initialize);
    }

    [Fact]
    public void FailedInitializationReleasesOwnershipAfterAdapterRollback()
    {
        var failure = new InvalidOperationException("Device creation failed.");
        var catalog = new TestCatalog { deviceFailure = failure };

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => new TestShell(catalog, false)));
        Assert.Equal(["input", "window", "platform"], catalog.retired);
        using var next = new OtherShell(new TestCatalog());
        next.Initialize();
        Assert.Equal(ShellState.Ready, next.state);
    }

    [Fact]
    public async Task ProductAppliesTheInputOwnerAfterItsFrameAndCancelsItWhenStopping()
    {
        var catalog = new TestCatalog();
        using var shell = new TestShell(catalog, suspendWhenHidden: true);
        using IInputBackend backend = catalog.source!.CreateBackend();
        var identities = new IdentityAllocator();
        var owner = new TextOwner();
        identities.Register(owner);
        var request = new TextInputRequest(owner.identity.runtimeIdentity!.Value, new TextInputArea(10f, 20f, 1f, 18f));
        backend.SetTextInput(request);
        await shell.RunAsync(new PollingShellFrameDriver(), smokeFrameLimit: 1);
        Assert.Collection(
            catalog.application.textRequests,
            value =>
            {
                Assert.NotNull(value);
                Assert.Equal(1u, value.windowID);
                Assert.Equal(request.owner, value.owner);
                Assert.Equal(request.area, value.area);
            },
            value => Assert.Null(value)
        );
    }

    [Fact]
    public async Task SuspensionReasonsComposeWithoutFramesOrBackgroundClockCatchUp()
    {
        var catalog = new TestCatalog();
        Stopwatch elapsed = Stopwatch.StartNew();
        using var shell = new TestShell(catalog, suspendWhenHidden: true);
        Assert.Equal(ShellState.Ready, shell.state);
        int opportunities = 0;
        var driver = new ScheduledShellFrameDriver(_ =>
        {
            switch (opportunities++)
            {
                case 1:
                    catalog.application.events.Enqueue(new WindowVisibilityChangedEvent(1, false));
                    catalog.application.events.Enqueue(new ApplicationSuspensionChangedEvent(true));
                    break;
                case 2:
                    Assert.Equal(ShellState.Suspended, shell.state);
                    Assert.Single(shell.frames);
                    catalog.application.events.Enqueue(new ApplicationSuspensionChangedEvent(false));
                    catalog.application.RequestRedraw();
                    Thread.Sleep(150);
                    break;
                case 3:
                    Assert.Equal(ShellState.Suspended, shell.state);
                    Assert.Single(shell.frames);
                    catalog.application.events.Enqueue(new WindowVisibilityChangedEvent(1, true));
                    break;
            }
            return ValueTask.CompletedTask;
        });
        Assert.Equal(0, await shell.RunAsync(driver, smokeFrameLimit: 2));
        Assert.Equal(4, opportunities);
        Assert.Equal([true, false], shell.suspensions);
        Assert.Equal(2, shell.frames.Count);
        Assert.True(shell.frames[1].totalTime < elapsed.Elapsed.TotalSeconds - 0.1);
        Assert.Equal(2, shell.smokeFrames);
        Assert.Equal(ShellState.Stopped, shell.state);
        Assert.Equal(0, catalog.application.redrawSubscribers);
        await Assert.ThrowsAsync<InvalidOperationException>(() => shell.RunAsync(driver));
        shell.Dispose();
        Assert.Equal(ShellState.Disposed, shell.state);
        Assert.Equal(["render", "input", "window", "platform"], catalog.retired);
    }

    [Fact]
    public async Task SecondaryWindowAndVisibilityPolicyDoNotSuspendTheHost()
    {
        var catalog = new TestCatalog();
        using var shell = new TestShell(catalog, suspendWhenHidden: false);
        catalog.application.events.Enqueue(new WindowVisibilityChangedEvent(1, false));
        catalog.application.events.Enqueue(new WindowVisibilityChangedEvent(2, false));
        await shell.RunAsync(new PollingShellFrameDriver(), smokeFrameLimit: 1);
        Assert.Empty(shell.suspensions);
        Assert.Single(shell.frames);
        Assert.Equal(ShellState.Stopped, shell.state);
    }

    [Fact]
    public async Task ExecutionAndStoppingFailuresAreBothRetainedAndCallbacksDetach()
    {
        var catalog = new TestCatalog();
        using var shell = new TestShell(catalog, suspendWhenHidden: true)
        {
            frameFailure = new InvalidOperationException("frame failure"),
            stoppingFailure = new InvalidOperationException("stopping failure")
        };
        AggregateException failure = await Assert.ThrowsAsync<AggregateException>(
            () => shell.RunAsync(new PollingShellFrameDriver(), smokeFrameLimit: 1)
        );
        Assert.Contains(shell.frameFailure, failure.InnerExceptions);
        Assert.Contains(shell.stoppingFailure, failure.InnerExceptions);
        Assert.Equal(ShellState.Faulted, shell.state);
        Assert.Equal(0, catalog.application.redrawSubscribers);
        Assert.Equal(0, shell.smokeFrames);
        shell.Dispose();
        Assert.Equal(["render", "input", "window", "platform"], catalog.retired);
    }

    [Fact]
    public async Task CancellationStopsWithoutClaimingSmokeCompletion()
    {
        var catalog = new TestCatalog();
        using var shell = new TestShell(catalog, suspendWhenHidden: true);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shell.RunAsync(
            new PollingShellFrameDriver(),
            smokeFrameLimit: 1,
            cancellationToken: cancellation.Token
        ));
        Assert.Equal(ShellState.Stopped, shell.state);
        Assert.Equal(0, shell.smokeFrames);
        Assert.Empty(shell.frames);
        Assert.Equal(0, catalog.application.redrawSubscribers);
    }

    private sealed class OtherShell(TestCatalog catalog) : ShellHost(catalog, new ShellOptions
    {
        adapters = TestCatalog.ADAPTERS
    })
    {
        public void Initialize() => InitializeAdapterResources();

        protected override void OnFrame(ShellFrame frame) {}
    }

    private sealed class TestShell : ShellHost
    {
        public TestShell(
            TestCatalog catalog,
            bool suspendWhenHidden
        ) : base(catalog, new ShellOptions
        {
            adapters = TestCatalog.ADAPTERS,
            suspendWhenHidden = suspendWhenHidden
        })
        {
            InitializeAdapterResources();
        }

        public List<ShellFrame> frames { get; } = [];
        public List<bool> suspensions { get; } = [];
        public Exception? frameFailure { get; init; }
        public Exception? stoppingFailure { get; init; }
        public int smokeFrames { get; private set; }

        protected override void OnFrame(ShellFrame frame)
        {
            if (frameFailure is not null)
            {
                throw frameFailure;
            }
            frames.Add(frame);
        }

        protected override void OnSuspensionChanged(bool isSuspended) => suspensions.Add(isSuspended);

        protected override void OnSmokeCompleted(int frameCount) => smokeFrames = frameCount;

        protected override void OnStopping()
        {
            if (stoppingFailure is not null)
            {
                throw stoppingFailure;
            }
        }
    }

    private sealed class TestCatalog : IAdapterCatalog, IPlatformBackendFactory, IInputBackendFactory,
        IRenderingBackendFactory, IStorageBackendFactory, IAudioBackendFactory, ITextBackendFactory, IUIBackendFactory
    {
        public static readonly AdapterSelection ADAPTERS = new()
        {
            platform = new PlatformBackendID(PlatformBackendID.SDL3),
            input = new InputBackendID(InputBackendID.EVENTS),
            rendering = new RenderingBackendID(RenderingBackendID.BGFX),
            storage = new StorageBackendID(StorageBackendID.FILE_SYSTEM),
            audio = new AudioBackendID(AudioBackendID.MINI_AUDIO),
            text = new TextBackendID(TextBackendID.FREE_TYPE_HARF_BUZZ),
            ui = new UIBackendID(UIBackendID.RML_UI)
        };

        public TestCatalog()
        {
            this.application = new TestApplication(retired);
        }

        public TestApplication application { get; }
        public int applicationCount { get; private set; }
        public Action? onCreateApplication { get; init; }
        public Exception? deviceFailure { get; init; }
        public TestInputSource? source { get; private set; }
        public List<string> retired { get; } = [];
        public IPlatformBackendFactory platform => this;
        public IInputBackendFactory input => this;
        public IRenderingBackendFactory rendering => this;
        public IStorageBackendFactory storage => this;
        public IAudioBackendFactory audio => this;
        public ITextBackendFactory text => this;
        public IUIBackendFactory ui => this;
        IReadOnlyList<PlatformBackendID> IPlatformBackendFactory.supportedBackends => [ADAPTERS.platform];
        IReadOnlyList<InputBackendID> IInputBackendFactory.supportedBackends => [ADAPTERS.input];
        IReadOnlyList<RenderingBackendID> IRenderingBackendFactory.supportedBackends => [ADAPTERS.rendering];
        IReadOnlyList<StorageBackendID> IStorageBackendFactory.supportedBackends => [ADAPTERS.storage];
        IReadOnlyList<AudioBackendID> IAudioBackendFactory.supportedBackends => [ADAPTERS.audio];
        IReadOnlyList<TextBackendID> ITextBackendFactory.supportedBackends => [ADAPTERS.text];
        IReadOnlyList<UIBackendID> IUIBackendFactory.supportedBackends => [ADAPTERS.ui];

        public IPlatformApplication CreateApplication(PlatformBackendID backend)
        {
            applicationCount++;
            onCreateApplication?.Invoke();
            return application;
        }

        public IInputEventSource CreateEventSource(
            InputBackendID backend,
            IPlatformWindow window,
            bool acceptAllWindows
        ) => source = new TestInputSource(retired);

        public IRenderDevice CreateDevice(
            RenderingBackendID backend,
            RenderingBackendOptions options
        ) => deviceFailure is null ? new TestRenderDevice(retired) : throw deviceFailure;

        public IAudioDevice CreateDevice(
            AudioBackendID backend,
            AudioBackendOptions options = default
        ) => throw new NotSupportedException();

        public IApplicationStorage CreateStorage(
            StorageBackendID backend,
            StorageScope scope
        ) => throw new NotSupportedException();

        public ITextBackend CreateBackend(TextBackendID backend) => throw new NotSupportedException();

        public IUIBackend CreateBackend(UIBackendID backend) => throw new NotSupportedException();

        public IRenderLayerCompositionProgramProvider CreateCompositionProgramProvider(RenderingBackendID backend)
            => throw new NotSupportedException();
    }

    private sealed class TestApplication(List<string> retired) : IPlatformApplication
    {
        private Action<uint>? m_redraw;
        public bool pending { get; set; }
        public Queue<Event> events { get; } = new();
        public int redrawSubscribers { get; private set; }
        public List<PlatformTextInputRequest?> textRequests { get; } = [];

        public event Action<uint>? redrawRequested
        {
            add
            {
                m_redraw += value;
                redrawSubscribers++;
            }
            remove
            {
                m_redraw -= value;
                redrawSubscribers--;
            }
        }

        public void SetTextInput(PlatformTextInputRequest? request) => textRequests.Add(request);

        public IPlatformWindow CreateWindow(PlatformWindowOptions options) => new TestWindow(retired);

        public bool PollEvent(out Event? evnt) => events.TryDequeue(out evnt);

        public IReadOnlyList<IPlatformWindow> GetWindows() => [];

        public void RequestRedraw() => m_redraw?.Invoke(1);

        public void Dispose()
        {
            if (pending)
            {
                throw new RetirementPendingException("Platform retirement is pending.");
            }
            retired.Add("platform");
        }
    }

    private sealed class TestWindow(List<string> retired) : IPlatformWindow
    {
        public uint windowID => 1;
        public string title => "Lifecycle fixture";
        public int width => 32;
        public int height => 32;
        public int pixelWidth => 32;
        public int pixelHeight => 32;
        public bool isClosed { get; private set; }
        public bool isFocused => true;
        public bool supportsTextInput => true;

        public void RequestClose() => isClosed = true;

        public void Dispose() => retired.Add("window");
    }

    private sealed class TestInputSource(List<string> retired) : IInputEventSource
    {
        private readonly EventInputSource m_source = new(1, supportsTextInput: true);

        public IReadOnlyList<Guid> connectedGamepads => [];

        public TextInputRequest? textInputRequest => m_source.textInputRequest;

        public IInputBackend CreateBackend() => m_source.CreateBackend();

        public void ProcessEvent(Event evnt) => m_source.ProcessEvent(evnt);

        public void Dispose()
        {
            m_source.Dispose();
            retired.Add("input");
        }
    }

    private sealed class TestRenderDevice(List<string> retired) : IRenderDevice
    {
        public GraphicsCapabilities capabilities => throw new NotSupportedException();
        public uint generation => 1;
        public RenderPresentationSize? primaryPresentationSize { get; private set; }
        public bool primaryPresentationEncodesSrgb => true;

        public void SetVerticalSync(bool enabled) {}

        public void BeginFrame() => throw new NotSupportedException();

        public uint EndFrame() => throw new NotSupportedException();

        public void Execute(
            CompiledRenderGraph graph,
            ulong frameIndex
        ) => throw new NotSupportedException();

        public void SetPrimaryPresentationSize(RenderPresentationSize? size) => primaryPresentationSize = size;

        public PersistentTextureHandle CreateTexture(
            RenderTextureDescriptor descriptor,
            string name
        ) => throw new NotSupportedException();

        public void UpdateTexture(
            PersistentTextureHandle texture,
            ReadOnlySpan<byte> data,
            int mipLevel = 0,
            int arrayLayer = 0
        ) => throw new NotSupportedException();

        public void UpdateTextureRegion(
            PersistentTextureHandle texture,
            RenderTextureRegion region,
            ReadOnlySpan<byte> data
        ) => throw new NotSupportedException();

        public RenderTextureReadbackHandle BeginTextureReadback(
            PersistentTextureHandle texture,
            int mipLevel = 0
        ) => throw new NotSupportedException();

        public bool TryGetTextureReadback(
            RenderTextureReadbackHandle readback,
            out RenderTextureReadbackResult? result
        ) => throw new NotSupportedException();

        public bool CancelTextureReadback(RenderTextureReadbackHandle readback) => throw new NotSupportedException();

        public void DestroyTexture(PersistentTextureHandle texture) => throw new NotSupportedException();

        public PersistentBufferHandle CreateBuffer(
            PersistentBufferDescriptor descriptor,
            ReadOnlySpan<byte> initialData,
            string name
        ) => throw new NotSupportedException();

        public void UpdateBuffer(
            PersistentBufferHandle buffer,
            ReadOnlySpan<byte> data,
            int startElement = 0
        ) => throw new NotSupportedException();

        public void DestroyBuffer(PersistentBufferHandle buffer) => throw new NotSupportedException();

        public GraphicsPipelineHandle CreateGraphicsPipeline(
            GraphicsPipelineDescriptor descriptor,
            string name
        ) => throw new NotSupportedException();

        public void DestroyGraphicsPipeline(GraphicsPipelineHandle pipeline) => throw new NotSupportedException();

        public ComputePipelineHandle CreateComputePipeline(
            ComputePipelineDescriptor descriptor,
            string name
        ) => throw new NotSupportedException();

        public void DestroyComputePipeline(ComputePipelineHandle pipeline) => throw new NotSupportedException();

        public void Dispose() => retired.Add("render");
    }

    private sealed class TextOwner : IdentityObject;
}
