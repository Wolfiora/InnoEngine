using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Inno.Adapter;
using Inno.Adapter.Audio;
using Inno.Adapter.Input;
using Inno.Adapter.Presentation;
using Inno.Adapter.Storage;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Layers;
using Inno.Core.Logging;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Editor.Audio;
using Inno.Editor.Automation;
using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Project;
using Inno.Editor.Rendering;
using Inno.Editor.ScriptExecution;
using Inno.Editor.Scripting;
using Inno.Engine.Default;
using Inno.Extensibility.Modules;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Platform;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.Shell;
using Inno.Storage;
using Inno.Storage.Runtime;

using ShellHost = Inno.Shell.Shell;

namespace Inno.Editor.Interactive;

/// <summary>
/// Editor product host built on the common backend-neutral composition shell.
/// </summary>
internal sealed class EditorHost : ShellHost
{
    private const string LOG_DIRECTORY_NAME = "Logs";
    private const string BOOT_LOG_FILE_NAME = "EditorBoot.log";
    private readonly AssetSample m_assetSample = new();

    private readonly DefaultEngine m_composition = new();
    private readonly EditorLaunchOptions m_launch;
    private readonly IAuthoringAdapterCatalog m_authoringAdapters;
    private readonly HashSet<uint> m_focusedWindowIDs = [];
    private readonly PresentationBackendID m_presentationBackend;
    private readonly EditorHostResourceStack m_resources;
    private readonly string m_bootLogPath;
    private IPresentationContext? m_presentation;
    private EditorProductSession? m_productSession;
    private IEditorAudioHost? m_audio;
    private Renderer? m_rendering;
    private LayerStack? m_layers;
    private EditorLayer? m_editorLayer;
    private EditorViewportInputs? m_viewportInputs;
    private bool m_shutdownStateSaved;
    private DiagnosticHub? m_diagnostics;
    private Action? m_frameCompletion;

    private EditorHost(
        EditorLaunchOptions launch,
        string projectDirectory,
        string bootLogPath
    ) : base(launch.adapterCatalog, launch.shell)
    {
        m_launch = launch;
        m_authoringAdapters = launch.adapterCatalog;
        m_presentationBackend = launch.presentation;
        this.projectDirectory = projectDirectory;
        m_bootLogPath = bootLogPath;
        m_resources = new EditorHostResourceStack(
            exception => AppendBootLog(bootLogPath, $"Teardown failure: {exception}")
        );
    }

    /// <summary>
    /// Gets the normalized project directory owned by this host.
    /// </summary>
    public string projectDirectory { get; }

    /// <summary>
    /// Records that the shared composition run loop is starting.
    /// </summary>
    protected override void OnStarting() => BootLog("Run loop start.");

    /// <summary>
    /// Applies editor focus policy before accepting an orderly application or primary-window exit.
    /// </summary>
    /// <param name="evnt">
    /// Backend-neutral event produced by the common shell.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the editor should stop after processing the event.
    /// </returns>
    protected override bool ShouldExit(Event evnt)
    {
        UpdateFocusedWindows(evnt);
        if (evnt is ApplicationQuitEvent)
        {
            if (!hasCompletedFrame)
            {
                BootLog("Ignored early ApplicationQuitEvent before first frame.");
                return false;
            }
            BootLog($"Exit requested by event: {evnt.GetType().Name}.");
            return true;
        }

        bool shouldExit = evnt is WindowCloseEvent closeEvent
                          && closeEvent.windowID == primaryWindow.windowID;
        if (shouldExit)
        {
            BootLog($"Exit requested by event: {evnt.GetType().Name}.");
        }
        return shouldExit;
    }

    /// <summary>
    /// Routes one backend-neutral platform event into the active editor runtime session.
    /// </summary>
    /// <param name="evnt">
    /// Event produced by the common shell.
    /// </param>
    protected override void OnEvent(Event evnt) => productSession.EnqueueEvent(evnt);

    /// <summary>
    /// Advances authoring services, the edit runtime session, and editor presentation for one frame.
    /// </summary>
    /// <param name="frame">
    /// Immutable timing and identity for the current shell frame.
    /// </param>
    protected override void OnFrame(ShellFrame frame)
    {
        m_composition.audio.BeginFrame();
        try
        {
            UpdateEditor(frame);
            rendering.RenderFrame(frame.deltaTime, () => Present(frame));
        }
        finally
        {
            m_composition.audio.EndFrame();
        }
    }

    /// <inheritdoc/>
    protected override PlatformTextInputRequest? GetTextInputRequest()
    {
        if (m_presentation?.textInputRequest is { } presentationRequest) return presentationRequest;
        return m_viewportInputs?.TryGetTextInput(out uint windowID, out TextInputRequest? request) == true
               ? new PlatformTextInputRequest(windowID, request!.owner, request.area)
               : null;
    }

    /// <inheritdoc/>
    protected override void OnFrameCompleted()
    {
        Action? completion = m_frameCompletion;
        if (completion is not null)
        {
            m_frameCompletion = null;
        }
        using (productSession.EnterExecutionScope())
        using (rendering.EnterExecutionScope())
        using (productSession.EnterAudioExecutionScope())
        {
            completion?.Invoke();
            productSession.DrainFrameBoundary();
        }
    }

    /// <summary>
    /// Records successful completion of a bounded native smoke run.
    /// </summary>
    /// <param name="frameCount">
    /// Number of editor frames completed.
    /// </param>
    protected override void OnSmokeCompleted(int frameCount)
    {
        BootLog($"Smoke frame limit reached after {frameCount} frame(s).");
        var snapshot = new SmokeDiagnostics();
        DiagnosticHub hub = m_diagnostics ?? throw new InvalidOperationException("The Editor diagnostic owner is unavailable.");
        hub.RegisterSink(snapshot);
        hub.UnregisterSink(snapshot);
        string[] errors = snapshot.errors;
        foreach (string error in errors)
        {
            BootLog("Smoke diagnostic: " + error);
        }
        if (errors.Length != 0)
        {
            throw new InvalidOperationException(
                $"Native Editor smoke completed with {errors.Length} active error diagnostic(s). See the smoke diagnostics above."
            );
        }
    }

    /// <summary>
    /// Saves product-owned state before common adapter resources begin shutdown.
    /// </summary>
    protected override void OnStopping()
    {
        SaveBeforeShutdown();
        BootLog("Run loop end.");
    }

    /// <summary>
    /// Releases editor-owned resources before the common shell destroys shared adapters.
    /// </summary>
    protected override void DisposeProductResources()
    {
        BootLog("Dispose start.");
        List<Exception> cleanupFailures = [];
        try
        {
            m_editorLayer?.QuiescePlayMode();
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            cleanupFailures.Add(exception);
        }
        catch (Exception exception)
        {
            if (cleanupFailures.Count == 0) throw;
            cleanupFailures.Add(exception);
            throw new AggregateException(cleanupFailures);
        }

        try
        {
            m_resources.Dispose();
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            cleanupFailures.Add(exception);
        }
        catch (Exception exception)
        {
            if (cleanupFailures.Count == 0) throw;
            cleanupFailures.Add(exception);
            throw new AggregateException(cleanupFailures);
        }

        m_editorLayer = null;
        m_layers = null;
        m_rendering = null;
        m_audio = null;
        m_viewportInputs = null;

        try
        {
            m_productSession?.Dispose();
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(exception);
            throw new AggregateException(cleanupFailures);
        }

        m_productSession = null;
        if (cleanupFailures.Count > 0)
        {
            throw new AggregateException(cleanupFailures);
        }
        BootLog("Editor product resources released.");
    }

    /// <summary>
    /// Records completion only after the application has released the common Shell adapters.
    /// </summary>
    internal void ReportShutdownCompleted() => BootLog("Dispose end.");

    internal Task RetirePresentationAsync() => m_presentation?.RetireAsync() ?? Task.CompletedTask;

    internal static EditorHost Create(EditorLaunchOptions launch)
    {
        IAuthoringAdapterCatalog adapterCatalog = launch.adapterCatalog;
        AdapterSelection adapterSelection = launch.shell.adapters;
        if (!adapterSelection.rendering.isValid
            || !adapterCatalog.rendering.supportedBackends.Contains(adapterSelection.rendering)
            || !adapterCatalog.renderingAuthoring.supportedBackends.Contains(adapterSelection.rendering)
        ) {
            throw new NotSupportedException(
                $"Rendering backend '{adapterSelection.rendering}' requires paired runtime and authoring providers."
            );
        }
        string normalizedProject = PrepareProjectDirectory(launch.projectDirectory);
        string logDirectory = Path.Combine(normalizedProject, LOG_DIRECTORY_NAME);
        Directory.CreateDirectory(logDirectory);
        string bootLogPath = Path.Combine(logDirectory, BOOT_LOG_FILE_NAME);
        var host = new EditorHost(launch, normalizedProject, bootLogPath);
        try
        {
            host.Initialize();
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    private EditorProductSession productSession
        => m_productSession ?? throw new InvalidOperationException("The Editor product session is not initialized.");

    private IEditorAudioHost audio => m_audio ?? throw new InvalidOperationException("The Editor audio host is not initialized.");

    private Renderer rendering
        => m_rendering ?? throw new InvalidOperationException("The Editor rendering runtime is not initialized.");

    private LayerStack layers => m_layers ?? throw new InvalidOperationException("The Editor layer stack is not initialized.");

    private EditorLayer editorLayer => m_editorLayer ?? throw new InvalidOperationException("The Editor layer is not initialized.");

    private void UpdateEditor(ShellFrame frame)
    {
        if (frame.frameIndex == 0)
        {
            BootLog("About to execute first editor frame.");
        }

        using (rendering.EnterExecutionScope())
        using (productSession.EnterAudioExecutionScope())
        {
            editorLayer.isFocused = HasEditorFocus();
            editorLayer.totalTime = (float)frame.totalTime;
            // The platform has already routed the pointer press. Resolve its new focus before the Edit tick dispatches it.
            if (m_viewportInputs is { } inputs)
            {
                inputs.BeginFrame();
                foreach (PresentationViewportInput input in m_presentation!.CaptureViewportInput())
                {
                    inputs.Report(input.id, input.viewportID, input.origin, input.size, input.focused, input.hovered);
                }
                inputs.CompleteFrame();
            }
            productSession.Update(frame.deltaTime);
            using (productSession.EnterExecutionScope())
            using (productSession.EnterUIExecutionScope())
            {
                layers.OnUpdate(frame.deltaTime);
                layers.OnLateUpdate(frame.deltaTime);
            }
        }

        if (frame.frameIndex == 0)
        {
            BootLog("First editor frame completed.");
        }
    }

    /// <summary>
    /// Submits product UI requests while the host output pipeline is open.
    /// </summary>
    /// <param name="frame">
    /// The current application frame.
    /// </param>
    private void Present(ShellFrame frame)
    {
        using IDisposable scope = productSession.EnterExecutionScope();
        using IDisposable uiScope = productSession.EnterUIExecutionScope();
        layers.RenderFrame(frame.deltaTime);
    }

    private void Initialize()
    {
        bool overlayPushed = false;
        IPresentationContext? presentation = null;

        BootLog("EditorHost creation start.");
        InitializeAdapterResources();
        BootLog("Adapter resources initialized.");
        if (primaryWindow.isFocused)
        {
            m_focusedWindowIDs.Add(primaryWindow.windowID);
        }

        EngineHost? productEngine = null;
        EditorProject? productProject = null;
        EditorAudioHost? productAudio = null;
        EditorContext? auditionContext = null;
        var productOptions = new EditorHostOptions
        {
            projectDirectory = projectDirectory,
            dotnetHost = m_launch.buildContext.dotnetHost,
            presentationCompiler = m_launch.presentationCompiler,
            keyboard = m_launch.keyboard,
            initialLayoutDocument = m_launch.initialLayoutDocument,
            createEngineHost = m_launch.createEngineHost,
            executionWorker = m_launch.executionWorker,
            createPlayContentCompiler = m_launch.createPlayContentCompiler is { } createPlayContentCompiler
                                        ? (
                                            assets,
                                            engine
                                        ) => createPlayContentCompiler(assets, engine.serialization, engine.types)
                                        : null,
            createServices = owner => CreateLocalEditorServices(
                productAudio ?? throw new InvalidOperationException("The Editor audio host is not initialized."),
                new InputBackend(inputSource.CreateBackend),
                owner,
                productEngine ?? throw new InvalidOperationException("The Editor engine is not initialized."),
                productProject ?? throw new InvalidOperationException("The Editor project is not initialized.")
            ),
            configureEditSession = options => options with
            {
                createLogSink = m_launch.createSessionLogSink is null
                                ? null
                                : session => m_launch.createSessionLogSink(RuntimeSessionKind.Edit, session),
                maxFrameDeltaTime = 0.25f,
                maxFixedStepsPerFrame = 8,
                jobExecutionMode = RuntimeJobExecutionMode.WorkerPool
            },
            composeServices = composition =>
            {
                BootLog("Project opened. Composing Editor services.");
                productEngine = composition.engine;
                productProject = composition.project;
                m_diagnostics = composition.engine.diagnostics;
                ILogSink? hostLog = m_launch.createHostLogSink?.Invoke();
                if (hostLog is not null)
                {
                    if (hostLog is IDisposable disposableLog)
                    {
                        m_resources.Acquire(() => disposableLog, static log => log.Dispose());
                    }
                    m_resources.Register(() => composition.engine.logs.UnregisterSink(hostLog));
                    composition.engine.logs.RegisterSink(hostLog);
                }
                productAudio = composition.resources.Own(
                    new EditorAudioHost(
                        composition.engine.types,
                        composition.project.assets,
                        composition.engine.diagnostics,
                        () => adapters.audio.CreateDevice(adapterSelection.audio, new AudioBackendOptions()),
                        () => (
                            composition.project.settings.TryGet(
                                AudioProjectSettings.settingID,
                                out AudioProjectSettings? configured
                            )
                            && configured is not null
                            ? configured
                            : new AudioProjectSettings()
                        )
                    )
                );
                if (composition.execution is { } worker)
                {
                    productAudio.AttachAudition(
                        new EditorAudioAudition(
                            composition.project,
                            composition.project.assets,
                            worker,
                            () => (
                                auditionContext?.modules.TryGet(out IEditorLiveCompilation? scripting) == true
                                ? scripting.authoringCompilation
                                : null
                            )
                        )
                    );
                }
                m_audio = productAudio;
                return [productAudio];
            },
            deferReloadsToFrameBoundary = true
        };
        var productResources = new LifetimeScope();
        EditorProductSession activeProduct;
        try
        {
            activeProduct = EditorProductSession.Open(productOptions, productResources);
        }
        catch
        {
            _ = m_resources.Acquire(() => productResources, static resources => resources.Dispose());
            throw;
        }
        m_productSession = activeProduct;
        BootLog("Editor product session opened.");
        using IDisposable sessionScope = activeProduct.EnterExecutionScope();
        EngineHost engineHost = productEngine ?? activeProduct.engine;
        EditorProject activeAuthoring = productProject ?? activeProduct.project;
        EditorAudioHost activeAudio = productAudio ?? throw new InvalidOperationException("The Editor audio host is not initialized.");
        m_audio = activeAudio;

        var pipelines = new BuildPipelineFactory();
        BuildPipeline buildPipeline = pipelines.Create(
            m_launch.buildContext,
            m_launch.distribution,
            engineHost,
            activeAuthoring.assets,
            activeAuthoring.plugins,
            activeAuthoring.settings,
            activeAuthoring.compiler,
            m_launch.supportPackRoot
        );
        BuildSettings defaultBuildSettings = BuildSettings.CreateDefault(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(projectDirectory)),
            FindDefaultStartupScene(activeAuthoring.assets),
            m_launch.defaultBuildTarget
        );
        var buildSettings = new BuildSettingsStore(
            Path.Combine(projectDirectory, SettingsFileNames.BUILD),
            engineHost.serialization,
            defaultBuildSettings
        );
        LayerStack activeLayers = m_resources.Acquire(
            () => new LayerStack(() => activeProduct.CreateEventHub()),
            static stack => stack.Dispose()
        );
        m_layers = activeLayers;
        m_resources.Register(() =>
        {
            renderDevice.BeginFrame();
            try
            {
                presentation?.PrepareFrame(ulong.MaxValue);
            }
            finally
            {
                _ = renderDevice.EndFrame();
            }
        });

        var shaderCompiler = new ShaderCompiler(
            m_authoringAdapters.renderingAuthoring.CreateShaderCompilerToolchain(adapterSelection.rendering)
        );
        ITextureTargetCompiler textureCompiler = m_authoringAdapters.renderingAuthoring.CreateTextureTargetCompiler(
            adapterSelection.rendering
        );
        DiagnosticReporter renderDiagnostics = m_resources.Acquire(
            () => engineHost.diagnostics.CreateReporter(new DiagnosticSource("inno.editor.rendering", "Rendering")),
            static sink => sink.Dispose()
        );
        EditorRenderTargetArtifactProvider renderArtifacts = m_resources.Acquire(
            () => new EditorRenderTargetArtifactProvider(
                activeAuthoring.assets,
                engineHost.serialization,
                engineHost.types,
                shaderCompiler,
                textureCompiler,
                renderDiagnostics
            ),
            static provider => provider.Dispose()
        );
        presentation = m_resources.Acquire(
            () => m_authoringAdapters.presentation.CreateContext(
                m_presentationBackend,
                new PresentationBackendOptions
                {
                    platformApplication = platformApplication,
                    window = primaryWindow,
                    renderDevice = renderDevice,
                    features = PresentationFeatures.MultipleWindows
                               | PresentationFeatures.Docking
                               | PresentationFeatures.SmoothResize
                }
            ),
            static context => context.Dispose()
        );
        m_presentation = presentation;
        BootLog("Desktop presentation created.");
        m_resources.Register(() => m_presentation = null);
        EditorViewportInputs viewportInputs = m_resources.Acquire(
            () => new EditorViewportInputs(viewportID => (
                presentation.TryGetWindowID(viewportID, out uint windowID)
                && m_focusedWindowIDs.Contains(windowID)
                ? windowID
                : null
            )),
            static inputs => inputs.Dispose()
        );
        m_viewportInputs = viewportInputs;
        foreach (Guid connection in inputSource.connectedGamepads)
        {
            viewportInputs.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.Connected));
        }

        IInputEventSource CreateViewportSource(
            string viewportID,
            LifetimeScope resources
        ) {
            IInputEventSource source = resources.Own(
                adapters.input.CreateEventSource(adapterSelection.input, primaryWindow, acceptAllWindows: true)
            );
            resources.Own(
                viewportInputs.Register(
                    viewportID,
                    source.ProcessEvent,
                    () => source.textInputRequest,
                    () => source.connectedGamepads
                )
            );
            return source;
        }

        LifetimeScope gameResources = m_resources.Acquire(static () => new LifetimeScope(), static scope => scope.Dispose());
        IInputEventSource gameInputSource = CreateViewportSource(EditorViewportInputs.GAME_VIEW, gameResources);
        m_resources.Register(activeProduct.SubscribeEvents(viewportInputs.ProcessEvent).Dispose);
        var rendererOptions = new RendererOptions(
            renderDevice,
            renderDiagnostics,
            contributors: [presentation],
            targetArtifacts: renderArtifacts,
            compositionProgramProvider: adapters.rendering.CreateCompositionProgramProvider(adapterSelection.rendering)
        );
        var renderer = new Renderer(engineHost.types, rendererOptions, m_composition.rendering);
        m_resources.Register(renderer.Dispose);
        m_rendering = renderer;
        EditorReloadCoordinator reloadCoordinator = activeProduct.reloads;
        EditorRenderingHostService renderingHost = m_resources.Acquire(
            () => new EditorRenderingHostService(renderer, presentation, renderArtifacts, reloadCoordinator, viewportInputs),
            static service => service.Dispose()
        );
        EditorContext editorContext = activeProduct.context;
        auditionContext = editorContext;
        presentation.SetLayoutFile(null);
        presentation.LoadLayout(editorContext.presentationLayout);
        EditorConsole console = m_resources.Acquire(
            () => new EditorConsole(engineHost.logs, engineHost.diagnostics),
            static service => service.Dispose()
        );
        console.Start();
        ScriptExecutionSupervisor execution = activeProduct.execution
                                              ?? throw new InvalidOperationException("Desktop Play requires an execution worker.");
        var playLoop = new EditorPlayModeLoop
        {
            execution = new EditorPlayExecutionOptions
            {
                createSession = () => new ScriptExecutionSession(activeProduct.project, execution),
                inputBackend = new InputBackend(() =>
                {
                    viewportInputs.ReleaseFocus(EditorViewportInputs.GAME_VIEW);
                    viewportInputs.ReportOutput(EditorViewportInputs.GAME_VIEW, 0, 0, 0);
                    return gameInputSource.CreateBackend();
                }),
                encodeInput = new EditorExecutionInput().Encode,
                tryQuiesce = activeAudio.TryQuiesceAudition,
                beginPublishedPlay = activeAudio.SuspendEditAudio,
                releaseOutput = () =>
                {
                    viewportInputs.ReleaseFocus(EditorViewportInputs.GAME_VIEW);
                    viewportInputs.ReportOutput(EditorViewportInputs.GAME_VIEW, 0, 0, 0);
                    renderingHost.Release(EditorViewportInputs.GAME_VIEW);
                }
            }
        };
        List<object> hostServices = [];
        hostServices.AddRange(
            [
                new EditorPreviewOptions
                {
                    execution = playLoop.execution,
                    inputs = viewportInputs,
                    openInput = (
                        viewportID,
                        resources
                    ) => new InputBackend(CreateViewportSource(viewportID, resources).CreateBackend),
                    createServices = (
                        owner,
                        input
                    ) => CreateLocalEditorServices(
                        activeAudio,
                        input ?? throw new InvalidOperationException("Interactive previews require viewport input."),
                        owner,
                        engineHost,
                        activeAuthoring
                    )
                },
                new EditorAutomationServerOptions
                {
                    projectDirectory = projectDirectory,
                    discoveryDirectory = m_launch.automationDiscoveryDirectory
                },
                renderingHost,
                adapters.ui,
                viewportInputs,
                new EditorShaderCompilation(renderArtifacts, renderingHost),
                framePacing,
                console,
                buildPipeline,
                buildSettings
            ]
        );
        var layer = new EditorLayer(
            activeProduct,
            playLoop,
            presentation,
            editorContext,
            engineHost.logs,
            m_launch.createPresentation,
            hostServices.ToArray()
        )
        {
            isFocused = primaryWindow.isFocused
        };
        m_editorLayer = layer;
        m_resources.Register(() =>
        {
            using IDisposable scope = activeProduct.EnterExecutionScope();
            if (overlayPushed)
            {
                activeLayers.PopOverlay(layer);
            }
            else
            {
                layer.DisposeUnattached();
            }
        });
        activeLayers.PushOverlay(layer);
        overlayPushed = true;
        BootLog("Editor layer attached.");
        BootLog(
            $"Rendering initialized with {renderDevice.capabilities.backend} "
            + $"(views={renderDevice.capabilities.limits.maxViews})."
        );
        BootLog($"Primary presentation encodes sRGB: {renderDevice.primaryPresentationEncodesSrgb}.");
        BootLog(
            $"AssetPipeline initialized={activeAuthoring.assets.isInitialized} "
            + $"root='{activeAuthoring.assets.assetRoot}'."
        );
    }

    private IReadOnlyList<object> CreateLocalEditorServices(
        IEditorAudioHost activeAudio,
        InputBackend inputBackend,
        RuntimeSession owner,
        EngineHost engine,
        EditorProject activeAuthoring
    ) {
        ArgumentNullException.ThrowIfNull(activeAudio);
        if (owner.options.kind is not (RuntimeSessionKind.Edit or RuntimeSessionKind.Preview))
        {
            throw new ArgumentException("Interactive Editor services require an Edit or local Preview session.", nameof(owner));
        }
        return m_composition.CreateSessionServices(
            new EngineSessionComposition(
                owner,
                DefaultEngine.CreateAnimationOptions(owner, engine),
                adapters,
                adapterSelection,
                owner.options.kind == RuntimeSessionKind.Preview
                && activeAuthoring.settings.TryGet(InputProjectSettings.settingID, out InputProjectSettings? input)
                ? inputBackend with { profile = input?.profile }
                : inputBackend,
                activeAudio.CreateBackend(owner),
                owner.options.kind == RuntimeSessionKind.Edit
                ? activeAuthoring.assets
                : activeAuthoring.assets.ForScope(AssetDeploymentScope.Runtime),
                () => (
                    owner.options.kind == RuntimeSessionKind.Preview
                    ? new TransientApplicationStorage()
                    : adapters.storage.CreateStorage(
                        adapterSelection.storage,
                        new StorageScope(owner.options.applicationID)
                    )
                )
            )
        );
    }

    private bool HasEditorFocus() => m_focusedWindowIDs.Count > 0;

    private void SaveBeforeShutdown()
    {
        if (m_shutdownStateSaved || m_editorLayer is null)
        {
            return;
        }
        using IDisposable scope = productSession.EnterExecutionScope();
        try
        {
            m_shutdownStateSaved = m_editorLayer.PrepareShutdown();
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            // The layer is still attached. Its detach stage retries capture before releasing the workspace.
            BootLog("Project editor state capture deferred until action clients retire.");
            return;
        }
        BootLog(
            m_shutdownStateSaved
            ? "Project editor state frozen and saved before shutdown."
            : "Project editor state save failed before shutdown."
        );
    }

    private void UpdateFocusedWindows(Event evnt)
    {
        if (evnt is WindowFocusChangedEvent focusChanged)
        {
            if (focusChanged.isFocused)
            {
                m_focusedWindowIDs.Add(focusChanged.windowID);
            }
            else
            {
                m_focusedWindowIDs.Remove(focusChanged.windowID);
            }
        }
        else if (evnt is WindowCloseEvent closeEvent)
        {
            m_focusedWindowIDs.Remove(closeEvent.windowID);
        }
    }

    private void BootLog(string message) => AppendBootLog(m_bootLogPath, message);

    private string FindDefaultStartupScene(AssetPipeline assets)
    {
        foreach (AssetFileEntry entry in assets.GetFileSystemEntries(includeDirectories: false)
            .Where(static entry => entry.source == AssetSourceID.project)
            .Where(entry => !m_assetSample.IsRuntimeExcluded(entry.assetPath, isDirectory: false))
            .OrderBy(static entry => entry.assetPath.localPath, StringComparer.Ordinal)
        ) {
            if (assets.TryGetAssetType(entry.assetPath, out Type? type) && type == typeof(SceneAsset))
            {
                return entry.assetPath.ToString();
            }
        }
        return string.Empty;
    }

    private static string PrepareProjectDirectory(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            throw new ArgumentException("Project directory is required.", nameof(projectDirectory));
        }
        string normalizedPath = Path.GetFullPath(projectDirectory);
        if (File.Exists(normalizedPath))
        {
            throw new IOException($"Project directory '{normalizedPath}' points to a file.");
        }
        Directory.CreateDirectory(normalizedPath);
        return normalizedPath;
    }

    private static void AppendBootLog(
        string bootLogPath,
        string message
    ) {
        long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        string line = $"[{DateTime.Now:O}] [pid={Environment.ProcessId} tick={timestamp} hz={System.Diagnostics.Stopwatch.Frequency}] "
                      + message + Environment.NewLine;
        Console.Write(line);
        File.AppendAllText(bootLogPath, line);
    }

    private sealed class SmokeDiagnostics : IDiagnosticSink
    {
        private readonly Dictionary<DiagnosticSource, string[]> m_reports = [];

        /// <summary>
        /// Replaces the captured errors owned by one diagnostic source.
        /// </summary>
        /// <param name="report">
        /// The current immutable report whose error messages are copied into the smoke snapshot.
        /// </param>
        public void Replace(DiagnosticReport report)
            => m_reports[report.source] = report.diagnostics
                .Where(static diagnostic => diagnostic.severity == DiagnosticSeverity.Error)
                .Select(diagnostic => report.source.id + "/" + diagnostic.code + ": " + diagnostic.message)
                .ToArray();

        /// <summary>
        /// Removes errors when their diagnostic source is retired.
        /// </summary>
        /// <param name="source">
        /// The source whose captured report is no longer active.
        /// </param>
        public void Clear(DiagnosticSource source) => m_reports.Remove(source);

        internal string[] errors => m_reports.Values.SelectMany(static report => report).ToArray();
    }
}
