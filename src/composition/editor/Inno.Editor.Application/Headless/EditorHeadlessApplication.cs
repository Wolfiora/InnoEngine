using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Audio;
using Inno.Adapter.Input;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering;
using Inno.Adapter.Storage;
using Inno.Audio;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Settings;
using Inno.Editor.Audio;
using Inno.Editor.Automation;
using Inno.Editor.PlayMode;
using Inno.Editor.Project;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Engine.Default;
using Inno.Rendering;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.Application;

/// <summary>
/// Runs the shared Editor CLI without a window, presentation or a physical audio endpoint.
/// </summary>
/// <remarks>
/// Edit, Preview and Play sessions receive the same input, storage, text, UI, animation and audio subsystems as the
/// visible Editor. Input is virtual, application storage is transient, and audio advances through offline mixing.
/// The product platform composition supplies an offscreen GPU device with no presentation surface. Previews use the
/// same render graph and readback as the visible Editor.
/// </remarks>
public static class EditorHeadlessApplication
{
    /// <summary>
    /// Gets whether the arguments select a CLI client command that never opens a project in this process.
    /// </summary>
    /// <param name="arguments">
    /// The product command-line arguments.
    /// </param>
    /// <returns>
    /// <see langword="true"/> for <c>attach</c> and <c>sessions</c>; otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// Products route these commands to <see cref="Run"/> before any window, device or project composition.
    /// </remarks>
    public static bool IsClientCommand(string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments is ["attach", ..] or ["sessions", ..];
    }

    /// <summary>
    /// Runs one CLI command on the caller's thread and retires every created resource before returning.
    /// </summary>
    /// <param name="arguments">
    /// The shared Editor CLI arguments, such as <c>run --project &lt;directory&gt; --stdio</c>.
    /// </param>
    /// <param name="options">
    /// The borrowed platform composition for a project run. Client commands do not require it.
    /// </param>
    /// <param name="input">
    /// Borrowed line input for stdio requests.
    /// </param>
    /// <param name="output">
    /// Borrowed writer receiving only protocol responses.
    /// </param>
    /// <param name="error">
    /// Borrowed writer receiving session announcements and failures.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission, compilation or I/O.
    /// </param>
    /// <returns>
    /// The shared CLI exit code.
    /// </returns>
    public static int Run(
        string[] arguments,
        EditorHeadlessOptions? options,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        if (IsClientCommand(arguments))
        {
            return EditorCliApplication.Run(arguments, null, input, output, error, cancellationToken);
        }
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.createAdapterCatalog);
        ArgumentNullException.ThrowIfNull(options.createOffscreenDevice);
        ArgumentNullException.ThrowIfNull(options.keyboard);
        ArgumentNullException.ThrowIfNull(options.createEngineHost);
        ArgumentNullException.ThrowIfNull(options.createScriptModuleSource);
        using var composition = new Composition(options);
        return EditorCliApplication.Run(arguments, composition.Open, input, output, error, cancellationToken);
    }

    private static async Task PrepareScriptsAsync(
        EditorHost host,
        CancellationToken cancellationToken
    ) {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ScriptsReady(host))
            {
                return;
            }
            host.Update(0.01f);
            await Task.Delay(10, cancellationToken);
        }
    }

    private static EditorHost OpenHost(
        EditorHostOptions composition,
        LifetimeScope resources,
        CancellationToken cancellationToken
    ) {
        try
        {
            return EditorHost.Open(composition, resources, cancellationToken);
        }
        catch (TimeoutException exception)
        {
            string sessions = string.Join(
                ", ",
                EditorAutomationSessions.Discover(composition.automationDiscoveryDirectory!)
                    .Where(session => session.projectDirectory == composition.projectDirectory)
                    .Select(static session => session.sessionID.ToString("D"))
            );
            throw new InvalidOperationException(
                $"Project '{composition.projectDirectory}' could not acquire exclusive write ownership. "
                + "Use sessions list to verify a running owner, then attach --session <id>. "
                + $"Advertised sessions: {sessions}.",
                exception
            );
        }
    }

    private static bool ScriptsReady(EditorHost host)
    {
        if (!host.interactions.TryGetModule(out IEditorScriptCompilation? scripting) || scripting is null)
        {
            throw new InvalidOperationException("The windowless product did not compose formal project scripting.");
        }
        if (scripting.state == EditorScriptCompilationState.Failed)
        {
            string diagnostics = string.Join(
                Environment.NewLine,
                scripting.lastCompilation?.diagnostics.Select(static diagnostic => (
                    $"{diagnostic.id} {diagnostic.filePath}({diagnostic.line},{diagnostic.column}): {diagnostic.message}"
                )) ?? []
            );
            throw new InvalidOperationException(
                "Project scripts could not activate: " + scripting.progress.status + Environment.NewLine + diagnostics
            );
        }
        return scripting.state == EditorScriptCompilationState.Ready;
    }

    private sealed class LocalSession(
        EditorHostOptions options,
        string discoveryDirectory,
        Action<EditorHost?> hostChanged
    ) : IEditorCliSession
    {
        private readonly LifetimeScope m_resources = new();
        private EditorHost? m_host;
        private EditorAutomationSession? m_session;

        /// <inheritdoc/>
        public EditorAutomationSession session
            => m_session ?? throw new InvalidOperationException("The local endpoint has not completed preparation.");

        /// <inheritdoc/>
        public Task PrepareAsync(CancellationToken cancellationToken)
        {
            EditorHost host = OpenHost(options, m_resources, cancellationToken);
            m_host = host;
            hostChanged(host);
            return PrepareAndDiscoverSessionAsync(host, cancellationToken);
        }

        /// <inheritdoc/>
        public void Update(float deltaTime)
            => (m_host ?? throw new InvalidOperationException("The local host has not been opened.")).Update(deltaTime);

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_host is not null)
            {
                m_host.Dispose();
                m_host = null;
                hostChanged(null);
            }
            else
            {
                m_resources.Dispose();
            }
        }

        private async Task PrepareAndDiscoverSessionAsync(
            EditorHost host,
            CancellationToken cancellationToken
        ) {
            await PrepareScriptsAsync(host, cancellationToken);
            m_session = EditorAutomationSessions.Discover(discoveryDirectory).Single(
                candidate => candidate.processID == Environment.ProcessId && candidate.projectDirectory == host.project.projectDirectory
            );
        }
    }

    private sealed class Composition : IDisposable
    {
        private static readonly EditorViewportKindID GAME_VIEW_KIND = new("inno.editor.viewport.game");

        private readonly EditorHeadlessOptions m_options;
        private readonly EditorViewportInputs m_routing = new(static _ => null);
        private readonly EventInputSource m_editInput = CreateInputSource();
        private readonly EventInputSource m_gameInput = CreateInputSource();
        private readonly IDisposable m_gameView;
        private EditorHost? m_host;
        private IAuthoringAdapterCatalog? m_adapters;
        private EditorProject? m_project;
        private EditorAudioHost? m_audio;
        private RuntimeSubsystemPipeline? m_renderFrames;
        private RenderRuntime? m_rendering;
        private long m_frameIndex;
        private double m_frameTime;

        internal Composition(EditorHeadlessOptions options)
        {
            m_options = options;
            m_gameView = m_routing.Register(
                EditorViewportInputs.C_GAME_VIEW,
                m_gameInput.ProcessEvent,
                () => m_gameInput.textInputRequest,
                () => m_gameInput.connectedGamepads
            );
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            // The host lifetime already retired the audio and rendering owners inside the CLI run.
            m_gameView.Dispose();
            m_gameInput.Dispose();
            m_editInput.Dispose();
            m_routing.Dispose();
        }

        internal IEditorCliSession Open(
            EditorCliHostRequest request,
            CancellationToken cancellationToken
        ) => new LocalSession(CreateHostOptions(request), request.discoveryDirectory, host => m_host = host);

        private EditorHostOptions CreateHostOptions(EditorCliHostRequest request)
        {
            m_adapters = m_options.createAdapterCatalog(request.projectDirectory);
            return new EditorHostOptions
            {
                projectDirectory = request.projectDirectory,
                dotnetHost = request.dotnetHost,
                automationDiscoveryDirectory = request.discoveryDirectory,
                keyboard = m_options.keyboard,
                createEngineHost = m_options.createEngineHost,
                createScriptModuleSource = deployment => m_options.createScriptModuleSource(request.projectDirectory, deployment),
                composeServices = ComposeServices,
                runFrame = RunFrame,
                createSubsystems = session => Compose(session, m_editInput, Audio().BindRuntimeSubsystem(session)),
                previews = new EditorPreviewOptions
                {
                    inputs = m_routing,
                    createSubsystems = (
                        session,
                        resources,
                        viewportID
                    ) =>
                    {
                        EventInputSource source = resources.Own(CreateInputSource());
                        _ = resources.Own(
                            m_routing.Register(
                                viewportID,
                                source.ProcessEvent,
                                () => source.textInputRequest,
                                () => source.connectedGamepads
                            )
                        );
                        return Compose(session, source, Audio().BindRuntimeSubsystem(session));
                    }
                },
                playMode = new EditorPlayModeHostOptions
                {
                    inputs = m_routing,
                    createAudioDevice = CreateOfflineAudioDevice,
                    allowMutedDeviceFallback = false,
                    createSubsystems = (
                        session,
                        audio
                    ) => Compose(session, m_gameInput, audio)
                }
            };
        }

        private IReadOnlyList<object> ComposeServices(EditorProjectComposition composition)
        {
            EngineHost engine = composition.engine;
            EditorProject project = composition.project;
            IAuthoringAdapterCatalog adapters = m_adapters ?? throw new InvalidOperationException("The adapter catalog is not composed.");
            RenderingBackendID backend = m_options.adapters.rendering;
            m_project = project;
            IRenderDevice device = composition.resources.Own(m_options.createOffscreenDevice());
            if (device.primaryPresentationSize is not null
                || device.capabilities.backend == GraphicsApi.noop
                || !device.capabilities.Supports(GraphicsCapability.TextureReadback | GraphicsCapability.TextureBlit)
            ) {
                throw new NotSupportedException("The offscreen Editor requires a surface-free device with GPU texture readback and blit.");
            }
            m_audio = composition.resources.Own(
                new EditorAudioHost(
                    engine.types,
                    project.assets,
                    engine.diagnostics,
                    CreateOfflineAudioDevice,
                    AudioSettings,
                    allowMutedDeviceFallback: false
                )
            );
            DiagnosticReporter diagnostics = composition.resources.Own(
                engine.diagnostics.CreateReporter(new DiagnosticSource("inno.editor.rendering", "Rendering"))
            );
            EditorRenderTargetArtifactProvider artifacts = composition.resources.Own(
                new EditorRenderTargetArtifactProvider(
                    project.assets,
                    engine.serialization,
                    engine.types,
                    new ShaderCompiler(adapters.renderingAuthoring.CreateShaderCompilerToolchain(backend)),
                    adapters.renderingAuthoring.CreateTextureTargetCompiler(backend),
                    diagnostics
                )
            );
            var rendering = new RenderRuntime(
                engine.types,
                device,
                diagnostics,
                targetArtifacts: artifacts,
                compositionProgramProvider: adapters.rendering.CreateCompositionProgramProvider(backend)
            );
            // The pipeline owns the rendering runtime and retires it before the device it borrows.
            m_renderFrames = composition.resources.Own(engine.CreateHostPipeline(DefaultEngine.CreateHostSubsystems(rendering)));
            m_rendering = rendering;
            EditorRenderingHostService host = composition.resources.Own(
                new EditorRenderingHostService(rendering, null, artifacts, composition.reloads, m_routing)
            );
            return [host, artifacts, new EditorShaderCompilation(artifacts, host)];
        }

        private void UpdateGameViewOutput()
        {
            EditorHost host = m_host ?? throw new InvalidOperationException("The headless Editor host is not open.");
            EditorPlayModeLoop playModeLoop = host.playModeLoop
                                              ?? throw new InvalidOperationException(
                                                  "The host does not provide Play Mode."
                                              );
            if (!host.interactions.TryGetModule(out EditorRenderingModule? rendering)
                || rendering is null
                || !host.interactions.TryGetModule(out IEditorGameScenePresentation? scenePresentation)
                || scenePresentation is null
                || !host.interactions.TryGetModule(out IEditorPlayMode? playMode)
                || playMode is null
            ) {
                throw new InvalidOperationException(
                    "The host does not provide Game View rendering, Play Mode, and game-scene presentation services."
                );
            }

            GamePresentationSettings presentation = host.project.settings.Get<GamePresentationSettings>(
                GamePresentationSettings.settingID
            );
            int pixelWidth = presentation.referenceWidth;
            int pixelHeight = presentation.referenceHeight;
            using IDisposable presentationScope = playModeLoop.EnterPresentationScope();
            rendering.SetContentScope(EditorViewportInputs.C_GAME_VIEW, scenePresentation.Capture());
            rendering.SetOutputInput(
                EditorViewportInputs.C_GAME_VIEW,
                playMode.isPlaying
                ? m_routing.GetOutputInput(
                    EditorViewportInputs.C_GAME_VIEW,
                    playModeLoop.inputSnapshot,
                    pixelWidth,
                    pixelHeight
                )
                : RenderOutputInput.suspended
            );
            if (!rendering.TrySubmit(
                GAME_VIEW_KIND,
                EditorViewportInputs.C_GAME_VIEW,
                pixelWidth,
                pixelHeight,
                out EditorViewportOutput output
            )) {
                m_routing.ReportOutput(EditorViewportInputs.C_GAME_VIEW, 0, 0, 0);
                return;
            }
            m_routing.ReportOutput(
                EditorViewportInputs.C_GAME_VIEW,
                output.generation,
                output.pixelWidth,
                output.pixelHeight
            );
        }

        private void RunFrame(
            float deltaTime,
            Action update
        ) {
            RuntimeSubsystemPipeline frames = m_renderFrames ?? throw new InvalidOperationException("Rendering is not composed.");
            m_frameTime += deltaTime;
            var frame = new RuntimeFrame(m_frameIndex++, (float)m_frameTime, (float)m_frameTime, deltaTime, deltaTime, 1f, false);
            frames.BeginFrame(frame);
            try
            {
                using (m_rendering!.EnterExecutionScope())
                {
                    update();
                    UpdateGameViewOutput();
                }
                frames.Update(frame);
                frames.LateUpdate(frame);
                frames.RenderFrame(frame, static () => {});
            }
            finally
            {
                frames.EndFrame(frame);
            }
        }

        private IReadOnlyList<RuntimeSubsystemBinding> Compose(
            RuntimeSession session,
            IInputEventSource input,
            RuntimeSubsystemBinding audio
        ) {
            EditorProject project = m_project ?? throw new InvalidOperationException("Runtime sessions require the opened project.");
            return DefaultEngine.CreateSessionSubsystems(
                new EngineSessionComposition(
                    session,
                    m_adapters ?? throw new InvalidOperationException("The adapter catalog is not composed."),
                    m_options.adapters,
                    input,
                    project.assets,
                    AudioSettings,
                    static () => new TransientApplicationStorage(),
                    audio
                )
            );
        }

        private EditorAudioHost Audio()
            => m_audio ?? throw new InvalidOperationException("The audio host opens with the project.");

        private IAudioDevice CreateOfflineAudioDevice()
        {
            IAuthoringAdapterCatalog adapters = m_adapters ?? throw new InvalidOperationException("The adapter catalog is not composed.");
            return adapters.audio.CreateDevice(m_options.adapters.audio, new AudioBackendOptions { noDevice = true });
        }

        private AudioProjectSettings AudioSettings()
            => m_project is EditorProject project
               && project.settings.TryGet(AudioProjectSettings.settingID, out AudioProjectSettings? configured)
               && configured is not null
               ? configured
               : new AudioProjectSettings();

        private static EventInputSource CreateInputSource() => new(0, supportsTextInput: true);
    }
}
