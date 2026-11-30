using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Build;
using Inno.Core.Execution;
using Inno.Core.Settings;
using Inno.Editor.Audio;
using Inno.Editor.Automation;
using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Project;
using Inno.Runtime;

namespace Inno.Editor.Application;

/// <summary>
/// Owns a project, edit session and discovered authoring extensions without creating windows or UI contexts.
/// </summary>
/// <remarks>
/// Create, update, query and dispose this host on one owner thread. It uses the same interaction runtime,
/// plugin compilation and domain editing services as desktop composition. Saving document content is explicit.
/// </remarks>
public sealed class EditorHost : IDisposable
{
    private readonly LifetimeScope m_resources;
    private readonly int m_ownerThread;
    private readonly EditorInteractionRuntime m_runtime;
    private readonly EditorPlayModeLoop? m_playMode;
    private readonly Action<float, Action>? m_runFrame;
    private readonly Queue<Action> m_frameBoundary;
    private bool m_disposed;
    private bool m_retiring;
    private bool m_stateSaved;
    private float m_totalTime;

    private EditorHost(
        LifetimeScope resources,
        EditorProject project,
        RuntimeSession session,
        EditorInteractionRuntime runtime,
        EditorPlayModeLoop? playMode,
        Action<float, Action>? runFrame,
        Queue<Action> frameBoundary
    ) {
        m_resources = resources;
        m_runFrame = runFrame;
        m_frameBoundary = frameBoundary;
        m_ownerThread = Environment.CurrentManagedThreadId;
        m_runtime = runtime;
        m_playMode = playMode;
        this.project = project;
        this.session = session;
    }

    /// <summary>
    /// Gets the borrowed project services, valid until host retirement.
    /// </summary>
    public EditorProject project { get; }

    /// <summary>
    /// Gets the edit session owning scene identity and execution.
    /// </summary>
    public RuntimeSession session { get; }

    /// <summary>
    /// Gets the shared action, query and history entry point used by this host's extensions.
    /// </summary>
    public EditorInteractions interactions => m_runtime.interactions;

    /// <summary>
    /// Advances project reconciliation, runtime work and authoring extensions on the owner thread.
    /// </summary>
    /// <param name="deltaTime">
    /// A finite non-negative elapsed interval in seconds.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The interval is negative or non-finite.
    /// </exception>
    public void Update(float deltaTime)
    {
        EnsureOwner();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_retiring)
        {
            throw new InvalidOperationException("The editor host is retiring.");
        }
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        if (m_runFrame is null)
        {
            Advance(deltaTime);
        }
        else
        {
            m_runFrame(deltaTime, () => Advance(deltaTime));
            // Reload activation changes subsystem generations, which a product frame admits only after it ends.
            while (m_frameBoundary.TryDequeue(out Action? activation))
            {
                activation();
            }
        }
    }

    /// <summary>
    /// Saves editor state and retires extensions before scenes, project services and the engine.
    /// </summary>
    /// <remarks>
    /// Document changes are not implicitly saved. A retirement barrier leaves resources owned for a retry.
    /// Repeated disposal after success has no effect.
    /// </remarks>
    public void Dispose()
    {
        EnsureOwner();
        if (m_disposed)
        {
            return;
        }
        m_retiring = true;
        if (!m_stateSaved)
        {
            m_runtime.PrepareShutdown();
            m_runtime.context.SaveLayout();
            m_stateSaved = true;
        }
        try
        {
            m_resources.Dispose();
            m_disposed = true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            m_disposed = true;
            throw;
        }
    }

    /// <summary>
    /// Opens a project and activates its declared authoring modules on the current thread.
    /// </summary>
    /// <param name="options">
    /// Product-selected metadata, compiler and subsystem providers.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup before ownership is transferred to the returned host.
    /// </param>
    /// <returns>
    /// The owned host. The caller must continue pumping it while asynchronous compilation is pending.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// The project is already owned by another editor.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Startup was canceled.
    /// </exception>
    public static EditorHost Open(
        EditorHostOptions options,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.keyboard);
        ArgumentNullException.ThrowIfNull(options.createEngineHost);
        ArgumentNullException.ThrowIfNull(options.createScriptModuleSource);
        ArgumentNullException.ThrowIfNull(options.createSubsystems);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.dotnetHost);
        cancellationToken.ThrowIfCancellationRequested();
        var resources = new LifetimeScope();
        try
        {
            EngineHost engine = resources.Own(options.createEngineHost());
            EditorProject project = resources.Own(
                EditorProject.Open(options.projectDirectory, engine, options.dotnetHost, cancellationToken)
            );
            _ = resources.Own(AssetExecutionContext.EnterScope(project.assets));
            _ = resources.Own(ProjectSettingsExecutionContext.EnterScope(project.settings));
            var frameBoundary = new Queue<Action>();
            EditorReloadCoordinator reloads = options.runFrame is null
                                              ? new EditorReloadCoordinator()
                                              : new EditorReloadCoordinator(frameBoundary.Enqueue);
            IReadOnlyList<object> productServices = options.composeServices?.Invoke(
                new EditorProjectComposition { engine = engine, project = project, reloads = reloads, resources = resources }
            ) ?? [];
            RuntimeSession session = resources.Own(
                engine.CreateSession(new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Edit,
                    applicationID = "inno.editor",
                    jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                    createSubsystems = options.createSubsystems,
                    referenceResolvers = [project.assets]
                })
            );
            _ = resources.Own(session.EnterExecutionScope());
            var context = new EditorContext(project.projectDirectory, options.keyboard);
            EditorConsole console = resources.Own(new EditorConsole(engine.logs, engine.diagnostics));
            console.Start();
            List<object> services =
            [
                engine,
                engine.modules,
                engine.diagnostics,
                console,
                engine.types,
                engine.serialization,
                session,
                session.identities,
                project.assets,
                project.identities,
                project.plugins,
                project.compiler,
                project.settings,
                reloads,
                options.createScriptModuleSource,
                .. productServices
            ];
            if (options.defaultBuildSettings is BuildSettings defaults)
            {
                services.Add(
                    new BuildSettingsStore(
                        Path.Combine(project.projectDirectory, SettingsFileNames.C_BUILD),
                        engine.serialization,
                        defaults
                    )
                );
            }
            if (options.previews is not null)
            {
                services.Add(options.previews);
            }
            if (options.previews?.inputs is EditorViewportInputs inputs)
            {
                services.Add(inputs);
            }
            EditorPlayModeLoop? playMode = options.playMode is EditorPlayModeHostOptions play
                                           ? ComposePlayMode(play, engine, project, services, resources)
                                           : null;
            if (options.automationDiscoveryDirectory is string discovery)
            {
                services.Add(new EditorAutomationServerOptions
                {
                    projectDirectory = project.projectDirectory,
                    discoveryDirectory = discovery
                });
            }
            EditorInteractionRuntime runtime = resources.Own(
                new EditorInteractionRuntime(context, engine.types, engine.logs, services.ToArray())
            );
            cancellationToken.ThrowIfCancellationRequested();
            runtime.Start();
            return new EditorHost(resources, project, session, runtime, playMode, options.runFrame, frameBoundary);
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    private void Advance(float deltaTime)
    {
        project.Update();
        session.Tick(deltaTime);
        m_playMode?.Tick(deltaTime);
        m_totalTime += deltaTime;
        m_runtime.Update(new EditorFrame(deltaTime, m_totalTime, true));
        m_runtime.Flush();
    }

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Editor host operations must run on their owning thread.");
        }
    }

    private static EditorPlayModeLoop ComposePlayMode(
        EditorPlayModeHostOptions play,
        EngineHost engine,
        EditorProject project,
        List<object> services,
        LifetimeScope resources
    ) {
        ArgumentNullException.ThrowIfNull(play.createAudioDevice);
        ArgumentNullException.ThrowIfNull(play.createSubsystems);
        EditorAudioHost audio = resources.Own(
            new EditorAudioHost(
                engine.types,
                project.assets,
                engine.diagnostics,
                play.createAudioDevice,
                () => (
                    project.settings.TryGet(AudioProjectSettings.settingID, out AudioProjectSettings? configured)
                    && configured is not null
                    ? configured
                    : new AudioProjectSettings()
                )
            )
        );
        var loop = new EditorPlayModeLoop();
        services.Add(audio);
        services.Add(loop);
        services.Add(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            applicationID = "inno.editor.play",
            fixedDeltaTime = 1f / 60f,
            maxFrameDeltaTime = 0.25f,
            maxFixedStepsPerFrame = 8,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createSubsystems = owner => play.createSubsystems(owner, audio.BindRuntimeSubsystem(owner)),
            referenceResolvers = [project.assets]
        });
        return loop;
    }
}
