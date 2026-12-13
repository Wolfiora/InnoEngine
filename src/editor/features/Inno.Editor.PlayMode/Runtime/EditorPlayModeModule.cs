using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Events;
using Inno.Core.Logging;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

[EditorModule("play-mode", order: 220)]
internal sealed class EditorPlayModeModule : EditorModule, IEditorPlayMode, IEditorPlayModeRuntime
{
    private readonly EditorPlayModeController m_controller;
    private readonly IEditorScenePlayMode m_scenes;
    private readonly EditorPlayModeLoop m_loop;
    private readonly EditorReloadCoordinator m_reloads;

    private readonly IEditorInteractionHost m_interactions;
    private readonly EditorViewportInputs m_viewportInputs;
    private EventHub? m_clientRetirementEvents;
    private IDisposable? m_reloadRegistration;
    private IDisposable? m_journalSubscription;

    internal EditorPlayModeModule(
        EditorPlayModeLoop loop,
        EngineHost engineHost,
        RuntimeSessionOptions runtimeOptions,
        IEditorScenePlayMode scenes,
        IEditorScriptCompilation scripting,
        IEditorInteractionHost interactions,
        EditorViewportInputs viewportInputs,
        EditorReloadCoordinator reloads,
        IEditorAudioHost audio
    ) {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(viewportInputs);
        ArgumentNullException.ThrowIfNull(reloads);
        m_loop = loop;
        m_scenes = scenes;
        m_reloads = reloads;
        m_interactions = interactions;
        m_viewportInputs = viewportInputs;
        m_controller = new EditorPlayModeController(
            engineHost,
            runtimeOptions,
            scenes,
            scripting,
            interactions,
            engineHost.logs,
            audio
        ) { execution = loop.execution };
    }

    /// <summary>
    /// Gets whether the current transition must prevent lower-priority editor updates.
    /// </summary>
    public override bool blocksFollowingUpdates
        => state is EditorPlayModeState.Compiling or EditorPlayModeState.Preparing or EditorPlayModeState.Stopping;

    /// <summary>
    /// Gets the current lifecycle state observed by callers.
    /// </summary>
    public EditorPlayModeState state => m_controller.state;

    /// <summary>
    /// Gets whether an isolated runtime session is actively simulating.
    /// </summary>
    public bool isPlaying => m_controller.isPlaying;

    /// <inheritdoc/>
    public bool isPaused => m_controller.isPaused;

    /// <inheritdoc/>
    public long frameCount => m_controller.frameCount;

    /// <summary>
    /// Gets the most recent transition failure, or <see langword="null"/> when no failure is active.
    /// </summary>
    public string? lastFailure => m_controller.lastFailure;

    /// <summary>
    /// Gets the isolated log session that owns the current Play Mode request.
    /// </summary>
    public LogSessionID activeSessionID => m_controller.activeSessionID;

    RuntimeSession? IEditorPlayModeRuntime.session => session;

    /// <inheritdoc/>
    public IDisposable ListenStateChanges(Action<EditorPlayModeState> listener) => m_controller.ListenStateChanges(listener);

    /// <summary>
    /// Requests entry after the active script generation becomes ready.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a new entry request was accepted; otherwise, <see langword="false"/>.
    /// </returns>
    public bool EnterPlayMode() => m_controller.EnterPlayMode();

    /// <summary>
    /// Requests disposal of the active runtime session or dismisses a failed transition.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when entry was cancelled or a new exit request was accepted; otherwise, <see langword="false"/>.
    /// </returns>
    public bool ExitPlayMode() => m_controller.ExitPlayMode();

    /// <inheritdoc/>
    public bool Pause() => m_controller.Pause();

    /// <inheritdoc/>
    public bool Resume() => m_controller.Resume();

    /// <inheritdoc/>
    public bool Step(int frames) => m_controller.Step(frames);

    ReadOnlyMemory<byte>? IEditorPlayModeRuntime.InspectAnimation(
        ReadOnlyMemory<byte> query,
        bool edit
    ) => m_controller.InspectAnimation(query, edit);

    internal RuntimeSession? session => m_controller.session;

    internal ScriptExecutionSession? world => m_controller.world;

    internal ulong outputGeneration => m_viewportInputs.GetOutputGeneration(EditorViewportInputs.GAME_VIEW);

    /// <summary>
    /// Initializes this feature after its owning runtime has activated all required services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        m_reloadRegistration = m_reloads.RegisterGuard(m_controller);
        try
        {
            m_clientRetirementEvents = m_interactions.events.CreateHub();
            m_clientRetirementEvents.Listen<EditorActionClientRetiringEvent>(
                message =>
                    m_viewportInputs.ReleaseClientVirtualFocus(message.clientID)
            );
            m_loop.Attach(m_controller);
            m_journalSubscription = m_controller.ListenStateChanges(state =>
            {
                if (state is EditorPlayModeState.Stopping or EditorPlayModeState.Editing or EditorPlayModeState.Failed)
                {
                    ReleaseVirtualInput();
                }
                Journal(state);
            });
        }
        catch
        {
            m_loop.Detach(m_controller);
            m_clientRetirementEvents?.Dispose();
            m_clientRetirementEvents = null;
            m_reloadRegistration.Dispose();
            m_reloadRegistration = null;
            throw;
        }
    }

    /// <summary>
    /// Advances this feature once using the current editor or runtime frame state.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnUpdate(EditorContext context) => m_controller.AdvanceTransition();

    /// <summary>
    /// Stops this feature before its owning runtime releases generation-scoped services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        ReleaseVirtualInput();
        m_controller.Quiesce();
        m_controller.Dispose();
        m_loop.Detach(m_controller);
        m_journalSubscription?.Dispose();
        m_journalSubscription = null;
        m_clientRetirementEvents?.Dispose();
        m_clientRetirementEvents = null;
        m_reloadRegistration?.Dispose();
        m_reloadRegistration = null;
    }

    /// <summary>
    /// Releases resources retained by this feature after it has stopped.
    /// </summary>
    protected override void OnDispose()
    {
        m_loop.Detach(m_controller);
        ReleaseVirtualInput();
        m_journalSubscription?.Dispose();
        m_journalSubscription = null;
        m_clientRetirementEvents?.Dispose();
        m_clientRetirementEvents = null;
        m_controller.Quiesce();
        m_controller.Dispose();
        m_reloadRegistration?.Dispose();
        m_reloadRegistration = null;
    }

    internal IReadOnlyList<GameScene> PresentedScenes(IReadOnlyList<Guid>? loaded = null)
    {
        if (world is null)
        {
            return session?.scenes.loadedScenes ?? [];
        }
        IEditorSceneWorkspace workspace = (IEditorSceneWorkspace)m_scenes;
        Dictionary<Guid, GameScene> scenes = workspace.scenes.ToDictionary(static scene => scene.identity.persistentID);
        return (loaded ?? world.ReadState().sceneIDs).Where(scenes.ContainsKey).Select(id => scenes[id]).ToArray();
    }

    internal bool EnterPlayMode(int? randomSeed) => m_controller.EnterPlayMode(randomSeed);

    private void ReleaseVirtualInput() => m_viewportInputs.ReleaseVirtualFocus(EditorViewportInputs.GAME_VIEW);

    private void Journal(EditorPlayModeState state)
        => m_interactions.eventJournal.Append(
            EditorEventKinds.PLAY_MODE,
            "play-mode",
            state.ToString(),
            new System.Collections.Generic.Dictionary<string, string>
            {
                ["frame"] = m_controller.frameCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["failure"] = m_controller.lastFailure ?? string.Empty
            }
        );
}
