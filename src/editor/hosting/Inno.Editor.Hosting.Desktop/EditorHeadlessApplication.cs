using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Adapter.Input;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering;
using Inno.Adapter.Storage;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Editor.Audio;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Engine.Default;
using Inno.Platform;
using Inno.Rendering;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.Hosting.Desktop;

/// <summary>
/// Runs the shared Editor CLI over the platform's complete default engine without a window, presentation or audio output.
/// </summary>
/// <remarks>
/// Edit, Preview and Play sessions receive the same input, storage, text, UI, animation and audio subsystems as the
/// visible Editor. Input is virtual, application storage is transient and audio is muted, so runs are repeatable and
/// leave no device or persistent side effects. The rendering device borrows a hidden platform window as its
/// primary surface and follows the same path as the visible Editor, so <c>preview/render</c> and
/// <c>preview/capture</c> render offscreen previews; the window is never shown and Editor UI is never drawn.
/// </remarks>
public static class EditorHeadlessApplication
{
    /// <summary>
    /// Runs one CLI command on the caller's thread and retires every created resource before returning.
    /// </summary>
    /// <param name="arguments">
    /// The shared Editor CLI arguments, such as <c>run --project &lt;directory&gt; --stdio</c>.
    /// </param>
    /// <param name="options">
    /// The borrowed platform composition.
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
        EditorHeadlessOptions options,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.createAdapterCatalog);
        ArgumentNullException.ThrowIfNull(options.keyboard);
        ArgumentNullException.ThrowIfNull(options.createEngineHost);
        ArgumentNullException.ThrowIfNull(options.createScriptModuleSource);
        using var composition = new Composition(options);
        return EditorCliApplication.Run(arguments, composition.CreateHostOptions, input, output, error, cancellationToken);
    }

    private sealed class Composition : IDisposable
    {
        private readonly EditorHeadlessOptions m_options;
        private readonly EditorViewportInputs m_routing = new(static _ => null);
        private readonly EventInputSource m_editInput = CreateInputSource();
        private readonly EventInputSource m_gameInput = CreateInputSource();
        private readonly IDisposable m_gameView;
        private IAuthoringAdapterCatalog? m_adapters;
        private EngineHost? m_engine;
        private EditorProject? m_project;
        private EditorAudioHost? m_audio;
        private RuntimeSubsystemPipeline? m_renderFrames;
        private RenderRuntime? m_rendering;
        private IPlatformApplication? m_platform;
        private long m_frameIndex;
        private double m_frameTime;

        internal Composition(EditorHeadlessOptions options)
        {
            m_options = options;
            m_gameView = m_routing.Register(
                EditorViewportInputs.C_GAME_VIEW,
                m_gameInput.ProcessEvent,
                () => m_gameInput.textInputRequest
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

        internal EditorHostOptions CreateHostOptions(EditorCliHostRequest request)
        {
            m_adapters = m_options.createAdapterCatalog(request.projectDirectory);
            return new EditorHostOptions
            {
                projectDirectory = request.projectDirectory,
                dotnetHost = request.dotnetHost,
                automationDiscoveryDirectory = request.discoveryDirectory,
                keyboard = m_options.keyboard,
                createEngineHost = () => m_engine = m_options.createEngineHost(),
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
                        _ = resources.Own(m_routing.Register(viewportID, source.ProcessEvent, () => source.textInputRequest));
                        return Compose(session, source, Audio().BindRuntimeSubsystem(session));
                    }
                },
                playMode = new EditorPlayModeHostOptions
                {
                    createAudioDevice = static () => new MutedAudioDevice(),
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
            m_audio = composition.resources.Own(
                new EditorAudioHost(
                    engine.types,
                    project.assets,
                    engine.diagnostics,
                    static () => new MutedAudioDevice(),
                    AudioSettings
                )
            );
            // Some graphics backends draw nothing without a primary surface, so a hidden window provides one.
            IPlatformApplication platform = composition.resources.Own(adapters.platform.CreateApplication(m_options.adapters.platform));
            IPlatformWindow surface = composition.resources.Own(
                platform.CreateWindow(
                    new PlatformWindowOptions
                    {
                        title = "Inno Editor Headless",
                        width = 64,
                        height = 64,
                        resizable = false,
                        highPixelDensity = false,
                        visible = false
                    }
                )
            );
            m_platform = platform;
            IRenderDevice device = composition.resources.Own(
                adapters.rendering.CreateDevice(backend, new RenderingBackendOptions { window = surface, verticalSync = false })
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

        private void RunFrame(
            float deltaTime,
            Action update
        ) {
            RuntimeSubsystemPipeline frames = m_renderFrames ?? throw new InvalidOperationException("Rendering is not composed.");
            // The hidden surface has no observers; draining keeps the platform session responsive.
            while (m_platform!.PollEvent(out _))
            {
            }
            m_frameTime += deltaTime;
            var frame = new RuntimeFrame(m_frameIndex++, (float)m_frameTime, (float)m_frameTime, deltaTime, deltaTime, 1f, false);
            frames.BeginFrame(frame);
            try
            {
                using (m_rendering!.EnterExecutionScope())
                {
                    update();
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

        private static EventInputSource CreateInputSource() => new(0, supportsTextInput: true);

        private EditorAudioHost Audio()
            => m_audio ?? throw new InvalidOperationException("The audio host opens with the project.");

        private AudioProjectSettings AudioSettings()
            => m_project is EditorProject project
               && project.settings.TryGet(AudioProjectSettings.settingID, out AudioProjectSettings? configured)
               && configured is not null
               ? configured
               : new AudioProjectSettings();
    }
}
