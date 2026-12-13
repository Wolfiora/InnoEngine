using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter;
using Inno.Adapter.Input;
using Inno.Adapter.Rendering;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Platform;
using Inno.Rendering;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Shell;

/// <summary>
/// Owns the backend-neutral window, event pump, input source, rendering device, and host frame lifecycle.
/// </summary>
public abstract class Shell : IDisposable
{
    private readonly IAdapterCatalog m_adapterCatalog;
    private readonly AdapterSelection m_adapterSelection;
    private readonly bool m_suspendWhenHidden;
    private readonly RetirementBarrier m_retirement = new("Composition Shell");
    private ShellManager? m_manager;
    private int m_transition;
    private List<Exception>? m_retirementFailures;
    private IPlatformApplication? m_platformApplication;
    private IPlatformWindow? m_primaryWindow;
    private IInputEventSource? m_inputSource;
    private IRenderDevice? m_renderDevice;
    private RuntimeSubsystemPipeline? m_subsystems;
    private bool m_exitRequested;
    private bool m_hasRun;
    private bool m_stoppingNotified;
    private bool m_disposed;
    private bool m_frameActive;
    private Stopwatch? m_timer;
    private double m_previousTime;
    private int m_frameCount;
    private int? m_smokeFrameLimit;
    private bool? m_appliedVerticalSync;
    private bool m_allowBlockingPacing;
    private bool m_applicationSuspended;
    private bool m_primaryWindowHidden;

    /// <summary>
    /// Creates the backend-neutral host resources shared by Player and Editor products.
    /// </summary>
    /// <param name="adapterCatalog">
    /// Catalog that resolves explicit backend selections without leaking implementation types.
    /// </param>
    /// <param name="options">
    /// Primary-window and rendering policy.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="adapterCatalog"/> or <paramref name="options"/> is null.
    /// </exception>
    protected Shell(
        IAdapterCatalog adapterCatalog,
        ShellOptions options
    ) {
        ArgumentNullException.ThrowIfNull(adapterCatalog);
        m_adapterCatalog = adapterCatalog;
        ArgumentNullException.ThrowIfNull(options);
        m_adapterSelection = options.adapters;
        m_suspendWhenHidden = options.suspendWhenHidden;
        this.options = options;
        this.framePacing = new FramePacingOptions { verticalSync = options.verticalSync };
    }

    /// <summary>
    /// Gets the mutable presentation cadence applied at the next complete host frame.
    /// Zero maximum frame rate means no software frame limit.
    /// </summary>
    public FramePacingOptions framePacing { get; }

    /// <summary>
    /// Gets the current owner-thread lifecycle state, including suspension and failed retirement.
    /// </summary>
    public ShellState state { get; private set; }

    /// <summary>
    /// Runs one shell lifecycle using an explicitly selected owner-thread frame driver.
    /// </summary>
    /// <param name="driver">
    /// The host's scheduling policy; it must execute frames on their owning thread.
    /// </param>
    /// <param name="smokeFrameLimit">
    /// An optional positive frame count for bounded verification.
    /// </param>
    /// <param name="cancellationToken">
    /// Requests termination before the next frame.
    /// </param>
    /// <returns>
    /// Zero after orderly shutdown; lifecycle and scheduling failures propagate.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The frame driver is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The smoke frame limit is not positive.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Adapter resources are missing or the shell has already run.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Scheduling was canceled.
    /// </exception>
    public async Task<int> RunAsync(
        IShellFrameDriver driver,
        int? smokeFrameLimit = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(driver);
        PrepareRun(smokeFrameLimit, driver.allowsBlockingPacing);
        platformApplication.redrawRequested += Redraw;
        Exception? failure = null;
        try
        {
            state = ShellState.Running;
            OnStarting();
            await driver.RunAsync(AdvanceFrame, cancellationToken);
            CompleteSmokeRun();
        }
        catch (OperationCanceledException canceled) when (cancellationToken.IsCancellationRequested)
        {
            failure = canceled;
        }
        catch (Exception executionFailure)
        {
            state = ShellState.Faulted;
            failure = executionFailure;
        }
        finally
        {
            platformApplication.redrawRequested -= Redraw;
            try
            {
                NotifyStopping();
            }
            catch (Exception stoppingFailure)
            {
                state = ShellState.Faulted;
                failure = failure is null
                          ? stoppingFailure
                          : new AggregateException("Shell execution and stopping both failed.", failure, stoppingFailure);
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return 0;
    }

    /// <summary>
    /// Releases product resources followed by rendering, input, window, and platform resources.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Initialization or retirement is already in progress.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Cleanup failed and process ownership is retained.
    /// </exception>
    /// <remarks>
    /// A stopped Shell still owns the process. Only successful retirement admits the next Shell.
    /// </remarks>
    public void Dispose()
    {
        BeginTransition();
        try
        {
            if (m_disposed)
            {
                return;
            }
            Release(NotifyStopping, ref m_retirementFailures);
            if (m_platformApplication is not null)
            {
                Release(() => m_platformApplication.SetTextInput(null), ref m_retirementFailures);
            }
            Release(RetireProductResources, ref m_retirementFailures);
            ReleaseAdapters();
            m_disposed = true;
            if (m_retirementFailures is not null)
            {
                throw new AggregateException("One or more composition-shell resources could not be released.", m_retirementFailures);
            }
            ReleaseOwnership();
            state = ShellState.Disposed;
            GC.SuppressFinalize(this);
        }
        catch
        {
            state = ShellState.Faulted;
            throw;
        }
        finally
        {
            Volatile.Write(ref m_transition, 0);
        }
    }

    /// <summary>
    /// Gets the implementation-neutral adapter catalog used by this product host.
    /// </summary>
    protected IAdapterCatalog adapters => m_adapterCatalog;

    /// <summary>
    /// Gets the immutable backend selection used by this product host.
    /// </summary>
    protected AdapterSelection adapterSelection => m_adapterSelection;

    /// <summary>
    /// Gets the active backend-neutral platform application.
    /// </summary>
    protected IPlatformApplication platformApplication
        => m_platformApplication
           ?? throw new InvalidOperationException("The composition shell adapter resources are not initialized.");

    /// <summary>
    /// Gets the active primary platform window.
    /// </summary>
    protected IPlatformWindow primaryWindow
        => m_primaryWindow
           ?? throw new InvalidOperationException("The composition shell adapter resources are not initialized.");

    /// <summary>
    /// Gets the shared input event source used to create isolated runtime-session backends.
    /// </summary>
    protected IInputEventSource inputSource
        => m_inputSource
           ?? throw new InvalidOperationException("The composition shell adapter resources are not initialized.");

    /// <summary>
    /// Gets the active backend-neutral rendering device.
    /// </summary>
    protected IRenderDevice renderDevice
        => m_renderDevice
           ?? throw new InvalidOperationException("The composition shell adapter resources are not initialized.");

    /// <summary>
    /// Gets the immutable shell creation options.
    /// </summary>
    protected ShellOptions options { get; }

    /// <summary>
    /// Gets whether at least one complete product frame has run.
    /// </summary>
    protected bool hasCompletedFrame { get; private set; }

    /// <summary>
    /// Borrows the EngineHost-owned pipeline used for application-wide output and services.
    /// </summary>
    /// <param name="pipeline">
    /// The started pipeline; its EngineHost remains responsible for retirement.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// A host pipeline is already configured.
    /// </exception>
    protected void UseHostPipeline(RuntimeSubsystemPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (m_subsystems is not null)
        {
            throw new InvalidOperationException("The Shell already has a host subsystem pipeline.");
        }
        m_subsystems = pipeline;
    }

    /// <summary>
    /// Creates common adapter resources after a derived product has prepared its non-window bootstrap state.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// This Shell cannot initialize or another Shell owns the process, including during startup and retirement.
    /// </exception>
    protected void InitializeAdapterResources()
    {
        BeginTransition();
        try
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (state != ShellState.Created)
            {
                throw new InvalidOperationException("The composition shell cannot initialize adapter resources in its current state.");
            }
            m_manager = ShellManager.Acquire();
            CreateAdapters();
        }
        finally
        {
            Volatile.Write(ref m_transition, 0);
        }
    }

    /// <summary>
    /// Requests an orderly exit after the current event or frame callback completes.
    /// </summary>
    protected void RequestExit() => m_exitRequested = true;

    /// <summary>
    /// Runs once immediately before the common event and frame loop starts.
    /// </summary>
    protected virtual void OnStarting() {}

    /// <summary>
    /// Receives one backend-neutral platform event after shared input routing and close evaluation.
    /// </summary>
    /// <param name="evnt">
    /// Event produced by the active platform adapter.
    /// </param>
    protected virtual void OnEvent(Event evnt) {}

    /// <summary>
    /// Receives an effective application suspension change at an event-pump safety point.
    /// Repeated notifications and changes that leave another suspension reason active do not invoke this hook.
    /// </summary>
    /// <param name="isSuspended">
    /// Whether product frames and their clock are suspended after the change.
    /// </param>
    protected virtual void OnSuspensionChanged(bool isSuspended) {}

    /// <summary>
    /// Determines whether one event requests orderly product shutdown.
    /// </summary>
    /// <param name="evnt">
    /// Event produced by the active platform adapter.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the common loop should stop.
    /// </returns>
    protected virtual bool ShouldExit(Event evnt)
        => evnt is ApplicationQuitEvent
           || evnt is WindowCloseEvent close && close.windowID == primaryWindow.windowID;

    /// <summary>
    /// Advances one product-specific frame after all pending platform events have been dispatched.
    /// </summary>
    /// <param name="frame">
    /// Immutable timing and identity for the current shell frame.
    /// </param>
    protected abstract void OnFrame(ShellFrame frame);

    /// <summary>
    /// Submits product UI requests while the host output pipeline is open.
    /// </summary>
    /// <param name="frame">
    /// The current application frame.
    /// </param>
    protected virtual void OnPresentation(ShellFrame frame) {}

    /// <summary>
    /// Commits product work after presentation and all host frame scopes have closed.
    /// Runs on the shell owner thread after a successful frame, before the next event or frame.
    /// </summary>
    protected virtual void OnFrameCompleted() {}

    /// <summary>
    /// Selects the single focused text-entry owner after the product completes its frame.
    /// Graphical editors override this arbitration to include their presentation and embedded surfaces.
    /// </summary>
    /// <returns>
    /// A window-local caret request, or null when no focused control requests text entry.
    /// </returns>
    protected virtual PlatformTextInputRequest? GetTextInputRequest()
        => primaryWindow.isFocused && inputSource.textInputRequest is { } request
           ? new PlatformTextInputRequest(primaryWindow.windowID, request.owner, request.area)
           : null;

    /// <summary>
    /// Receives the final frame count only when a bounded smoke run reaches its requested frame limit.
    /// Closing a window or requesting an earlier exit does not report smoke completion.
    /// </summary>
    /// <param name="frameCount">
    /// Number of product frames completed by the smoke run.
    /// </param>
    protected virtual void OnSmokeCompleted(int frameCount) {}

    /// <summary>
    /// Runs once when the main loop is stopping while all product and adapter resources remain alive.
    /// </summary>
    protected virtual void OnStopping() {}

    /// <summary>
    /// Releases resources owned by the derived product before common adapter resources are destroyed.
    /// </summary>
    protected virtual void DisposeProductResources() {}

    private void BeginTransition()
    {
        if (Interlocked.CompareExchange(ref m_transition, 1, 0) != 0)
        {
            throw new InvalidOperationException("Shell initialization or retirement is already in progress.");
        }
    }

    private void CreateAdapters()
    {
        try
        {
            m_adapterSelection.Validate(m_adapterCatalog);
            m_platformApplication = m_adapterCatalog.platform.CreateApplication(m_adapterSelection.platform);
            m_primaryWindow = m_platformApplication.CreateWindow(options.window);
            m_inputSource = m_adapterCatalog.input.CreateEventSource(
                m_adapterSelection.input,
                m_primaryWindow,
                acceptAllWindows: false
            );
            m_renderDevice = m_adapterCatalog.rendering.CreateDevice(
                m_adapterSelection.rendering,
                new RenderingBackendOptions
                {
                    window = m_primaryWindow,
                    preferredGraphicsApi = options.preferredGraphicsApi,
                    verticalSync = options.verticalSync,
                    sRgbBackbuffer = options.sRgbBackbuffer,
                    forceSingleThreaded = options.forceSingleThreadedRendering
                }
            );
            UpdatePrimaryPresentationSize();
            state = ShellState.Ready;
        }
        catch (Exception failure)
        {
            state = ShellState.Faulted;
            try
            {
                ReleaseAdapters();
            }
            catch (Exception rollback)
            {
                throw new AggregateException("Adapter initialization and rollback failed.", failure, rollback);
            }
            if (m_retirementFailures is not null)
            {
                throw new AggregateException("Adapter initialization and rollback failed.", [failure, .. m_retirementFailures]);
            }
            if (new RetirementFailure(failure).FindPending() is null)
            {
                ReleaseOwnership();
            }
            else
            {
                m_retirementFailures = [failure];
            }
            throw;
        }
    }

    private void ReleaseAdapters()
    {
        if (m_renderDevice is not null)
        {
            Release(m_renderDevice.Dispose, ref m_retirementFailures);
            m_renderDevice = null;
        }
        if (m_inputSource is not null)
        {
            Release(m_inputSource.Dispose, ref m_retirementFailures);
            m_inputSource = null;
        }
        if (m_primaryWindow is not null)
        {
            Release(m_primaryWindow.Dispose, ref m_retirementFailures);
            m_primaryWindow = null;
        }
        if (m_platformApplication is not null)
        {
            Release(m_platformApplication.Dispose, ref m_retirementFailures);
            m_platformApplication = null;
        }
    }

    private void ReleaseOwnership()
    {
        m_manager?.Release();
        m_manager = null;
    }

    private bool AdvanceFrame()
    {
        if (m_exitRequested || primaryWindow.isClosed)
        {
            return false;
        }
        PumpEvents();
        if (m_exitRequested || primaryWindow.isClosed)
        {
            return false;
        }
        if (state == ShellState.Running && IsScheduledFrameDue())
        {
            DrawFrame();
        }
        else if (state != ShellState.Running && m_allowBlockingPacing)
        {
            Thread.Sleep(10);
        }
        return !m_exitRequested && !primaryWindow.isClosed;
    }

    private bool IsScheduledFrameDue()
    {
        int maximumRate = framePacing.maximumFrameRate;
        return m_allowBlockingPacing || !hasCompletedFrame || maximumRate <= 0
               || m_timer!.Elapsed.TotalSeconds >= m_previousTime + 1d / maximumRate;
    }

    private void PrepareRun(
        int? smokeFrameLimit,
        bool allowBlockingPacing
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_platformApplication is null || m_primaryWindow is null
            || m_inputSource is null || m_renderDevice is null
        ) {
            throw new InvalidOperationException("The composition shell adapter resources are not initialized.");
        }
        if (smokeFrameLimit is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(smokeFrameLimit));
        }
        if (m_hasRun || state != ShellState.Ready)
        {
            throw new InvalidOperationException("A composition shell can run only once.");
        }
        m_hasRun = true;
        m_timer = Stopwatch.StartNew();
        m_smokeFrameLimit = smokeFrameLimit;
        m_allowBlockingPacing = allowBlockingPacing;
    }

    private void Redraw(uint windowID)
    {
        if (state != ShellState.Running || !hasCompletedFrame || m_frameActive || m_exitRequested || primaryWindow.isClosed)
        {
            return;
        }
        if (windowID == primaryWindow.windowID)
        {
            UpdatePrimaryPresentationSize();
        }
        DrawFrame();
    }

    private void DrawFrame()
    {
        m_frameActive = true;
        try
        {
            bool verticalSync = framePacing.verticalSync;
            if (m_appliedVerticalSync != verticalSync)
            {
                renderDevice.SetVerticalSync(verticalSync);
                m_appliedVerticalSync = verticalSync;
            }
            double totalTime = m_timer!.Elapsed.TotalSeconds;
            float deltaTime = Math.Max(0f, (float)(totalTime - m_previousTime));
            var frame = new ShellFrame(m_frameCount, totalTime, deltaTime);
            var runtimeFrame = new RuntimeFrame(
                m_frameCount,
                (float)totalTime,
                (float)totalTime,
                deltaTime,
                deltaTime,
                1f,
                false
            );
            try
            {
                m_subsystems?.BeginFrame(runtimeFrame);
                OnFrame(frame);
                m_subsystems?.Update(runtimeFrame);
                m_subsystems?.LateUpdate(runtimeFrame);
                if (m_subsystems is not null)
                {
                    m_subsystems.RenderFrame(runtimeFrame, () => OnPresentation(frame));
                }
                else
                {
                    OnPresentation(frame);
                }
            }
            finally
            {
                m_subsystems?.EndFrame(runtimeFrame);
            }
            OnFrameCompleted();
            platformApplication.SetTextInput(GetTextInputRequest());
            m_previousTime = totalTime;
            m_frameCount++;
            hasCompletedFrame = true;
            if (m_smokeFrameLimit.HasValue && m_frameCount >= m_smokeFrameLimit.Value)
            {
                RequestExit();
            }
            int maximumRate = framePacing.maximumFrameRate;
            if (m_allowBlockingPacing && maximumRate > 0)
            {
                double remaining = 1d / maximumRate - (m_timer.Elapsed.TotalSeconds - totalTime);
                if (remaining > 0d)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(remaining));
                }
            }
        }
        finally
        {
            m_frameActive = false;
        }
    }

    private void CompleteSmokeRun()
    {
        if (m_smokeFrameLimit.HasValue && m_frameCount >= m_smokeFrameLimit.Value)
        {
            OnSmokeCompleted(m_frameCount);
        }
    }

    private void PumpEvents()
    {
        while (platformApplication.PollEvent(out Event? evnt))
        {
            if (evnt is null)
            {
                continue;
            }
            ApplySuspension(evnt);
            if (state == ShellState.Suspended && evnt is KeyEvent or MouseEvent or TextInputEvent)
            {
                continue;
            }
            if (evnt is not ApplicationSuspensionChangedEvent)
            {
                inputSource.ProcessEvent(evnt);
            }
            if (evnt is WindowResizeEvent resize && resize.windowID == primaryWindow.windowID)
            {
                UpdatePrimaryPresentationSize();
            }
            if (ShouldExit(evnt))
            {
                RequestExit();
                break;
            }
            OnEvent(evnt);
        }
    }

    private void RetireProductResources()
    {
        try
        {
            m_retirement.Wait(DisposeProductResources);
        }
        catch
        {
            state = ShellState.Faulted;
            throw;
        }
    }

    private void ApplySuspension(Event evnt)
    {
        switch (evnt)
        {
            case ApplicationSuspensionChangedEvent application:
                m_applicationSuspended = application.isSuspended;
                break;
            case WindowVisibilityChangedEvent window when window.windowID == primaryWindow.windowID:
                m_primaryWindowHidden = !window.isVisible;
                break;
            default:
                return;
        }
        UpdatePrimaryPresentationSize();
        bool suspended = m_applicationSuspended || (m_suspendWhenHidden && m_primaryWindowHidden);
        if (suspended == (state == ShellState.Suspended))
        {
            return;
        }
        if (suspended)
        {
            m_timer!.Stop();
            state = ShellState.Suspended;
        }
        else
        {
            m_timer!.Start();
            state = ShellState.Running;
        }
        if (suspended) platformApplication.SetTextInput(null);
        inputSource.ProcessEvent(new ApplicationSuspensionChangedEvent(suspended));
        OnSuspensionChanged(suspended);
    }

    private void UpdatePrimaryPresentationSize()
    {
        int width = primaryWindow.pixelWidth;
        int height = primaryWindow.pixelHeight;
        renderDevice.SetPrimaryPresentationSize(
            !primaryWindow.isClosed && !m_primaryWindowHidden && !m_applicationSuspended && width > 0 && height > 0
            ? new RenderPresentationSize(width, height)
            : null
        );
    }

    private void NotifyStopping()
    {
        if (m_stoppingNotified)
        {
            return;
        }
        m_stoppingNotified = true;
        bool faulted = state == ShellState.Faulted;
        state = ShellState.Stopping;
        try
        {
            List<Exception>? failures = null;
            if (m_platformApplication is not null)
            {
                Release(() => m_platformApplication.SetTextInput(null), ref failures);
            }
            Release(OnStopping, ref failures);
            if (failures?.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures is not null) throw new AggregateException("Shell stopping failed.", failures);
            state = faulted ? ShellState.Faulted : ShellState.Stopped;
        }
        catch
        {
            state = ShellState.Faulted;
            throw;
        }
    }

    private void Release(
        Action release,
        ref List<Exception>? failures
    ) {
        try
        {
            release();
        }
        catch (Exception pendingRetirement) when (new RetirementFailure(pendingRetirement).FindPending() is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures ??= [];
            failures.Add(exception);
        }
    }
}
