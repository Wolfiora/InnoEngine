using System;
using Inno.Core.Events;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Runtime;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

[EditorModule("play-mode", order = 220)]
internal sealed partial class EditorPlayModeModule : EditorModule, IEditorPlayMode, IEditorPanelModeSource
{
    private EditorPlayModeController m_controller = default!;
    private EditorPlayModeLoop m_loop = default!;
    private EditorReloadCoordinator m_reloads = default!;

    private IEditorInteractionHost m_interactions = default!;
    private EditorViewportInputs m_viewportInputs = default!;
    private EventHub? m_clientRetirementEvents;
    private IDisposable? m_reloadRegistration;
    private IDisposable? m_journalSubscription;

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
    public EditorPanelModes panelMode
        => state is EditorPlayModeState.Playing or EditorPlayModeState.Stopping ? EditorPanelModes.Play : EditorPanelModes.Edit;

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

    internal ScriptExecutionSession? world => m_controller.world;

    internal int? randomSeed => m_controller.randomSeed;

    internal ulong outputGeneration => m_viewportInputs.GetOutputGeneration(EditorViewportInputs.GAME_VIEW);

    internal string? outputUnavailableReason => m_viewportInputs.GetOutputUnavailableReason(EditorViewportInputs.GAME_VIEW);

    /// <summary>
    /// Initializes this feature after its owning runtime has activated all required services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        EditorPlayModeLoop loop = context.services.Get<EditorPlayModeLoop>();
        EngineHost engineHost = context.services.Get<EngineHost>();
        IEditorScenePlayMode scenes = context.modules.Get<IEditorScenePlayMode>();
        IEditorScriptCompilation scripting = context.modules.Get<IEditorScriptCompilation>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        EditorViewportInputs viewportInputs = context.services.Get<EditorViewportInputs>();
        EditorReloadCoordinator reloads = context.services.Get<EditorReloadCoordinator>();
        m_loop = loop;
        m_reloads = reloads;
        m_interactions = interactions;
        m_viewportInputs = viewportInputs;
        m_controller = new EditorPlayModeController(
            engineHost,
            scenes,
            scripting,
            interactions,
            engineHost.logs
        ) { execution = loop.execution };
        m_reloadRegistration = m_reloads.RegisterGuard(m_controller);
        try
        {
            m_clientRetirementEvents = m_interactions.events.CreateHub();
            m_clientRetirementEvents.Listen<EditorActionClientRetiringEvent>(
                message =>
                {
                    m_viewportInputs.ReleaseClientVirtualFocus(message.clientID);
                    CancelSimulation(message.clientID);
                }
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
    protected override void OnUpdate(EditorContext context)
    {
        // The preview and Play workers share the same publication slots.
        if (state == EditorPlayModeState.Preparing
            && m_interactions.TryGetModule(out EditorPreviewModule? previews)
            && previews is { hasExecution: true }
        ) {
            return;
        }
        m_controller.AdvanceTransition();
        PumpSimulations();
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases generation-scoped services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        if (m_controller is null)
        {
            return;
        }
        CancelSimulation(null);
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
