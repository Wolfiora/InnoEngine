using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Adapter.Input;
using Inno.Adapter.Presentation;
using Inno.Adapter.Storage;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Editor.Audio;
using Inno.Editor.PlayMode;
using Inno.Engine.Default;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.Hosting.Desktop;

/// <summary>
/// Runs the shared Editor CLI over the platform's complete default engine without a window, presentation or audio output.
/// </summary>
/// <remarks>
/// Edit, Preview and Play sessions receive the same input, storage, text, UI, animation and audio subsystems as the
/// visible Editor. Input is virtual, application storage is transient and audio is muted, so runs are repeatable and
/// leave no device or persistent side effects.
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
        private readonly EventInputSource m_editInput = new(0);
        private readonly EventInputSource m_gameInput = new(0);
        private readonly IDisposable m_gameView;
        private IAuthoringAdapterCatalog? m_adapters;
        private EngineHost? m_engine;
        private EditorProject? m_project;
        private EditorAudioHost? m_audio;

        internal Composition(EditorHeadlessOptions options)
        {
            m_options = options;
            m_gameView = m_routing.Register(
                EditorViewportInputs.C_GAME_VIEW,
                m_gameInput.ProcessEvent,
                () => m_gameInput.textInputRequest
            );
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
                projectOpened = OpenProject,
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
                        EventInputSource source = resources.Own(new EventInputSource(0));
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

        public void Dispose()
        {
            // Sessions retire with the host inside the CLI run, so the shared audio owner is idle here.
            m_audio?.Dispose();
            m_gameView.Dispose();
            m_gameInput.Dispose();
            m_editInput.Dispose();
            m_routing.Dispose();
        }

        private void OpenProject(EditorProject project)
        {
            EngineHost engine = m_engine ?? throw new InvalidOperationException("The engine host opens before its project.");
            m_project = project;
            m_audio = new EditorAudioHost(
                engine.types,
                project.assets,
                engine.diagnostics,
                static () => new MutedAudioDevice(),
                AudioSettings
            );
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

        private AudioProjectSettings AudioSettings()
            => m_project is EditorProject project
               && project.settings.TryGet(AudioProjectSettings.settingID, out AudioProjectSettings? configured)
               && configured is not null
               ? configured
               : new AudioProjectSettings();
    }
}
