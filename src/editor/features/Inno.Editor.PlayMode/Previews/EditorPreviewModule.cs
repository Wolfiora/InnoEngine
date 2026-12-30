using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio.Runtime;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

[EditorModule("preview-sessions", order = 210)]
internal sealed partial class EditorPreviewModule : EditorModule, IEditorPreviewSessions, IEditorPlayTestScope, IEditorReloadParticipant
{
    private const int CAPTURE_MAX_DIMENSION = 4096;
    private const int CAPTURE_PIXEL_STAGING_BYTES = 4 * 7;
    private const int CAPTURE_FIXED_STAGING_BYTES = 256 * 1024;

    private const long CLIENT_CAPTURE_BYTES = (long)CAPTURE_MAX_DIMENSION * CAPTURE_MAX_DIMENSION * CAPTURE_PIXEL_STAGING_BYTES
                                              + CAPTURE_FIXED_STAGING_BYTES;

    // A maximum-size capture needs just over 448 MiB; smaller captures can share the remaining headroom.
    private const long CAPTURE_STAGING_BYTES = 512L * 1024 * 1024;

    private static readonly EditorViewportKindID GAME = new("inno.editor.viewport.game");
    private readonly EditorPreviewPng m_encoder = new();
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly Dictionary<Guid, Preview> m_previews = [];
    private readonly List<WaitingStart> m_waiting = [];
    private readonly List<(Guid clientID, WeakReference<EditorActionArtifact> artifact)> m_captureHandoffs = [];
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private EngineHost m_engine = null!;
    private RuntimeSession m_editing = null!;
    private AssetPipeline m_assets = null!;
    private EditorPreviewOptions m_options = null!;
    private EditorReloadCoordinator m_reloads = null!;
    private IEditorInteractionHost m_interactions = null!;
    private ProjectSettingsStore m_settings = null!;
    private EventHub? m_events;
    private IDisposable? m_reloadRegistration;
    private ScriptExecutionSession? m_execution;
    private bool m_accepting;
    private long m_captureStagingBytes;

    /// <inheritdoc/>
    public bool TryGetOutput(
        Guid previewID,
        out EditorPreviewHandle output
    ) {
        EnsureQueryOwner();
        output = default;
        if (!m_previews.TryGetValue(previewID, out Preview? preview)
            || !preview.published
            || preview.retiring
            || preview.output is not EditorPreviewHandle current
        ) {
            return false;
        }
        output = current;
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorPreviewSnapshot> Capture() => CaptureAsync(0, int.MaxValue).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public IGenerationChange Capture(AssemblyReloadContext context) => new ReloadChange(this);

    /// <inheritdoc/>
    public void RefreshDiagnostics() {}

    /// <inheritdoc/>
    public void Run(
        GameScene source,
        int seed,
        Action<IEditorPlayTestWorld> test,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(test);
        cancellationToken.ThrowIfCancellationRequested();
        // Synchronous Play tests run back to back without an update to finish the previous retirement.
        if (m_retiringDocuments)
        {
            RetireExecution(wait: true);
            cancellationToken.ThrowIfCancellationRequested();
        }
        Guid clientID = Guid.NewGuid();
        EditorActionResult started = Start(
            source,
            clientID,
            new EditorPreviewStart { paused = true, randomSeed = seed },
            synchronous: true,
            completion: null,
            presentation: null,
            cancellationToken
        );
        if (!started.succeeded || started.objects.Count != 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The test preview could not start: " + started.message);
        }
        EditorObjectReference target = started.objects[0];
        EditorActionResult? refusal = FindOwned(target, clientID, out Preview? preview);
        if (refusal is not null)
        {
            throw new InvalidOperationException(refusal.message);
        }
        Preview owned = preview!;
        try
        {
            if (AttachRenderer(owned, 0, 0, cancellationToken) is null)
            {
                // Render the source once before the test can edit it. The first step opens the
                // simulation from the edited scene, so this snapshot must retire before the callback.
                using ScriptExecutionPreview? initial = owned.setup is not null && !owned.renderer!.HasContributors(GAME)
                                                        ? m_execution!.OpenPreview(owned.setup)
                                                        : null;
                owned.setup = null;
                _ = UpdateOutput(owned, initial, cancellationToken);
            }
            RuntimeSession session = owned.session!;
            using IDisposable execution = session.EnterExecutionScope();
            using IDisposable? audio = session.modules.TryGet(out AudioModule? runtimeAudio)
                                       ? runtimeAudio!.EnterExecutionScope()
                                       : null;
            using var ui = new RuntimeUIScope(session);
            GameScene scene = session.identities.Get<GameScene>(target.persistentID)
                              ?? throw new InvalidOperationException("The preview scene could not be resolved.");
            var world = new PlayTestWorld(this, owned, scene, cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                test(world);
            }
            finally
            {
                world.Retire();
            }
        }
        finally
        {
            BeginRetire(owned);
        }
    }

    internal EditorViewportInputs? inputs => m_options.inputs;

    internal bool hasExecution => m_execution is not null;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_engine = context.services.Get<EngineHost>();
        m_editing = context.services.Get<RuntimeSession>();
        m_workspace = context.modules.Get<IEditorSceneWorkspace>();
        m_assets = context.services.Get<AssetPipeline>();
        m_options = context.services.Get<EditorPreviewOptions>();
        m_reloads = context.services.Get<EditorReloadCoordinator>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
        m_settings = context.services.Get<ProjectSettingsStore>();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(m_options.maxSessions);
        m_events = m_interactions.events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(message =>
        {
            foreach (WaitingStart request in m_waiting.Where(item => item.clientID == message.clientID).ToArray())
            {
                CancelStart(request);
            }
            foreach (Preview preview in m_previews.Values.Where(value => value.clientID == message.clientID).ToArray())
            {
                Retire(preview);
            }
        });
        m_reloadRegistration = m_reloads.Register(this);
        m_accepting = true;
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        bool playing = IsPlaying();
        _ = DrainDocuments(false);
        if (playing || m_retiringDocuments || m_execution is not null && m_documents.Count == 0 && m_previews.Count == 0)
        {
            try
            {
                if (m_retiringDocuments ? !RetireExecution(false) : !RetireDocuments(wait: false))
                {
                    return;
                }
            }
            catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
            {
                // Keep ownership until the outstanding document render drains, then retry next frame.
                return;
            }
        }
        if (m_waiting.Count != 0)
        {
            ResumeStarts(playing);
        }
        foreach (Preview preview in m_previews.Values.ToArray())
        {
            if (preview.retiring || playing || !SourceExists(preview.source))
            {
                try
                {
                    Retire(preview);
                }
                catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
                {
                    continue;
                }
            }
            else if (preview.start is { } pending)
            {
                CompleteStart(preview, pending);
            }
            else if (preview.published && !preview.paused && preview.failure is null
                     && preview.TryAdvance(context.frame.deltaTime, out float deltaTime)
            ) {
                Tick(preview, deltaTime);
            }
            if (!preview.retiring && preview.published && preview.renderer is EditorRenderingModule renderer)
            {
                _ = UpdateOutput(preview);
                if (preview.capture is { } capture)
                {
                    capture.Advance(renderer, preview.viewportOutput, preview.renderFailure);
                    if (capture.canRetire)
                    {
                        try
                        {
                            RetireCapture(preview);
                        }
                        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
                        {
                            // A staged file still belongs to this capture; retry without interrupting other previews.
                        }
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => Stop();

    internal Task<EditorPreviewSnapshot[]> CaptureAsync(
        int offset,
        int count
    ) {
        EnsureQueryOwner();
        return Task.WhenAll(
            m_previews.Values.Where(static preview => preview.published)
                .OrderBy(static preview => preview.id)
                .Skip(offset)
                .Take(count)
                .Select(CapturePreviewAsync)
        );
    }

    internal (RuntimeSession session, ScriptExecutionPreview? worker) GetSession(Guid id)
    {
        EnsureQueryOwner();
        if (!m_previews.TryGetValue(id, out Preview? preview) || !preview.published || preview.retiring || preview.session is null)
        {
            throw new ArgumentException("The requested preview session is no longer available.");
        }
        return (preview.session, preview.worker);
    }

    internal EditorActionResult Start(EditorActionContext<GameScene, EditorPreviewStart> context)
        => Start(context.target, context.clientID, context.argument, false, null, null, context.cancellationToken);

    internal EditorActionResult Control(
        EditorActionContext context,
        GameScene target,
        string action
    ) {
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        Preview? preview = m_previews.Values.FirstOrDefault(candidate => (
            candidate.published
            && candidate.sceneReference == reference
        ));
        if (preview is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "This scene no longer belongs to an active preview.");
        }
        if (context.clientID == Guid.Empty || context.clientID != preview.clientID)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This preview belongs to another action client.");
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        if (action == EditorPreviewActionIDs.STOP)
        {
            BeginRetire(preview);
            return EditorActionResult.Success();
        }
        if (preview.retiring || preview.failure is not null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, preview.failure ?? "The preview is retiring.");
        }
        switch (action)
        {
            case EditorPreviewActionIDs.PAUSE:
                preview.paused = true;
                break;
            case EditorPreviewActionIDs.RESUME:
                preview.paused = false;
                break;
            case EditorPreviewActionIDs.STEP:
                if (!preview.paused)
                {
                    return EditorActionResult.Failure(EditorActionStatus.Conflict, "Pause the preview before requesting a single step.");
                }
                return Step(preview, 1);
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        return EditorActionResult.Success(preview.sceneReference);
    }

    internal EditorActionResult Step(
        GameScene target,
        Guid clientID,
        int frames
    ) {
        EditorActionResult? refusal = FindOwned(target, clientID, out Preview? preview);
        if (refusal is not null)
        {
            return refusal;
        }
        if (preview!.retiring || preview.failure is not null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, preview.failure ?? "The preview is retiring.");
        }
        if (!preview.paused)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Pause the preview before requesting steps.");
        }
        return Step(preview, frames);
    }

    internal (Guid id, long frame) GetPosition(GameScene scene)
    {
        Preview? preview = m_previews.Values.FirstOrDefault(candidate => candidate.sceneReference == EditorObjectReference.Capture(scene));
        if (preview is null || preview.retiring || !preview.paused)
        {
            throw new InvalidOperationException("The paused preview is no longer available.");
        }
        return (preview.id, preview.frameIndex);
    }

    internal ScriptExecutionPreview? GetExecution(GameScene scene)
        => m_previews.Values.FirstOrDefault(candidate => candidate.sceneReference == EditorObjectReference.Capture(scene))?.worker;

    internal EditorActionResult Render(EditorActionContext<GameScene, EditorPreviewRender> context)
    {
        EditorActionResult? refusal = FindOwned(context.target, context.clientID, out Preview? preview);
        if (refusal is not null)
        {
            return refusal;
        }
        if (preview!.capture?.state == EditorPreviewCaptureState.Pending)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Conflict,
                "The preview output cannot be configured during a pending capture."
            );
        }
        EditorActionResult? unavailable = AttachRenderer(
            preview,
            context.argument.pixelWidth,
            context.argument.pixelHeight,
            context.cancellationToken
        );
        if (unavailable is not null)
        {
            return unavailable;
        }
        string? failure = UpdateOutput(preview!, cancellationToken: context.cancellationToken);
        return failure is null
               ? EditorActionResult.Success(preview!.sceneReference)
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, failure);
    }

    internal EditorActionResult CaptureImage(EditorActionContext<GameScene, EditorPreviewCapture> context)
    {
        EditorActionResult? refusal = FindOwned(context.target, context.clientID, out Preview? preview);
        if (refusal is not null)
        {
            return refusal;
        }
        string path = context.argument.path;
        if (string.IsNullOrWhiteSpace(path)
            || !Path.IsPathFullyQualified(path)
            || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)
        ) {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                "The capture path must be an absolute path ending in '.png'."
            );
        }
        if (preview!.capture?.state == EditorPreviewCaptureState.Pending)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "A capture is already pending for this preview.");
        }
        if (preview.renderer is null && AttachRenderer(preview, 0, 0, context.cancellationToken) is EditorActionResult unavailable)
        {
            return unavailable;
        }
        try
        {
            RetireCapture(preview);
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The previous capture candidate is still retiring.");
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        if (m_previews.Values.Any(candidate => candidate.clientID == context.clientID && candidate.capture is not null))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "This action client already has a capture in progress or retiring."
            );
        }
        // Budget the readback copies, PNG compression buffers and final encoded array at worst-case RGBA8 size.
        long stagingBytes = (long)preview.pixelWidth * preview.pixelHeight * CAPTURE_PIXEL_STAGING_BYTES + CAPTURE_FIXED_STAGING_BYTES;
        (long hostBytes, long clientBytes) = CaptureHandoffUsage(context.clientID);
        if (stagingBytes > CAPTURE_STAGING_BYTES - m_captureStagingBytes - hostBytes
            || stagingBytes > CLIENT_CAPTURE_BYTES - clientBytes
        ) {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "The Preview capture staging budget is in use. Wait for another capture to retire."
            );
        }
        preview.capture = new EditorPreviewCaptureJob(
            Path.GetFullPath(path),
            preview.sceneReference,
            m_encoder,
            context.cancellationToken
        );
        preview.captureStagingBytes = stagingBytes;
        m_captureStagingBytes += stagingBytes;
        return EditorActionResult.Pending(preview.capture.completion);
    }

    internal IEnumerable<GameScene> OwnedScenes(Guid clientID)
        => m_previews.Values
            .Where(preview => preview.published && !preview.retiring && preview.clientID == clientID && clientID != Guid.Empty)
            .Select(preview => preview.session!.identities.Get<GameScene>(preview.sceneReference.persistentID))
            .OfType<GameScene>()
            .ToArray();

    internal EditorActionResult? FindViewport(
        GameScene target,
        Guid clientID,
        out string? viewportID
    ) {
        EditorActionResult? refusal = FindOwned(target, clientID, out Preview? preview);
        viewportID = refusal is null ? preview!.viewportID : null;
        return refusal;
    }

    private void CancelStart(WaitingStart request)
    {
        m_waiting.Remove(request);
        request.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "Preview startup was canceled."));
    }

    private void ResumeStarts(bool playing)
    {
        _ = m_interactions.TryGetModule(out IEditorLiveCompilation? scripting);
        foreach (WaitingStart request in m_waiting.ToArray())
        {
            if (playing || request.cancellationToken.IsCancellationRequested)
            {
                CancelStart(request);
                continue;
            }
            if (m_previews.Values.Any(static item => item.retiring))
            {
                continue;
            }
            GameScene? target = m_editing.scenes.loadedScenes.FirstOrDefault(
                scene => (
                    request.presentation is null
                    ? EditorObjectReference.Capture(scene) == request.source
                    : scene.identity.persistentID == request.source.persistentID
                )
            );
            try
            {
                if (target is not null && ShouldWaitForSession(scripting))
                {
                    continue;
                }
                m_waiting.Remove(request);
                if (target is null)
                {
                    request.completion.SetResult(
                        EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The preview source retired during compilation.")
                    );
                    continue;
                }
                EditorActionResult result = Start(
                    target,
                    request.clientID,
                    request.argument,
                    false,
                    request.completion,
                    request.presentation,
                    request.cancellationToken
                );
                if (result.completion is null)
                {
                    request.completion.SetResult(result);
                    if (!result.succeeded && request.presentation is not null) ReportRestartFailure(result.message);
                }
            }
            catch (Exception failure)
            {
                m_waiting.Remove(request);
                EditorActionStatus status = request.cancellationToken.IsCancellationRequested
                                            ? EditorActionStatus.Canceled
                                            : EditorActionStatus.Failed;
                request.completion.TrySetResult(EditorActionResult.Failure(status, failure.Message));
                if (request.presentation is not null) ReportRestartFailure(failure.Message);
                if (RetirementPendingException.Find(failure) is not null)
                {
                    throw;
                }
            }
        }
    }

    // A document export can still hold the generation after compilation has published.
    // Recheck admission for each start because the preceding one may have started another export.
    private bool ShouldWaitForSession(IEditorLiveCompilation? scripting)
        => m_retiringDocuments
           || m_options.execution is not null
              && scripting?.state is EditorScriptCompilationState.Initializing or EditorScriptCompilationState.Compiling
           || !m_engine.generations.TryEnsureReady("create a preview session");

    private void ReportRestartFailure(string? failure)
        => m_engine.logs.CreateLogger<EditorPreviewModule>().Write(LogLevel.Error, "Preview restart failed: {0}", [failure]);

    private EditorActionResult Start(
        GameScene target,
        Guid clientID,
        EditorPreviewStart argument,
        bool synchronous,
        TaskCompletionSource<EditorActionResult>? completion,
        Presentation? presentation,
        CancellationToken cancellationToken
    ) {
        if (!m_accepting || clientID == Guid.Empty || !CanStart(target))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "A preview requires an action client and a live editing scene while ordinary Play Mode is stopped."
            );
        }
        if (argument.frameRate is < 0 or > 240)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Preview frame rate must be between 0 and 240 Hz.");
        }
        if (m_previews.Values.Any(static item => item.retiring) && m_waiting.Any(static item => item.presentation is not null))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The previous preview generation is still retiring.");
        }
        int reserved = m_previews.Count + m_waiting.Count;
        if (reserved >= m_options.maxSessions
            || m_options.execution is not null && reserved >= ScriptExecutionFrame.PREVIEW_LIMIT
        ) {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The workspace's preview session capacity is full.");
        }
        if (argument.initialState is null || argument.initialState.Length > 4 * 1024 * 1024)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Preview initial state must contain at most 4 MiB.");
        }
        if (argument.initializer == Guid.Empty && argument.initialState.Length != 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Initial state requires an explicit initializer type.");
        }
        _ = m_interactions.TryGetModule(out IEditorLiveCompilation? scripting);
        if (!synchronous && completion is null && ShouldWaitForSession(scripting))
        {
            var request = new WaitingStart(clientID, EditorObjectReference.Capture(target), argument, null, cancellationToken);
            m_waiting.Add(request);
            return EditorActionResult.Pending(request.completion.Task);
        }
        if (m_retiringDocuments || m_options.execution is not null && scripting?.authoringCompilation is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Preview requires an active script generation.");
        }
        if (synchronous)
        {
            // A deterministic test can borrow an existing document worker only after its content read lease drains.
            m_execution?.WaitForPreparation(cancellationToken);
        }
        var preview = new Preview(clientID, EditorObjectReference.Capture(target), argument.paused, argument.frameRate)
        {
            id = presentation?.id ?? Guid.NewGuid(),
            presentation = presentation,
            restart = synchronous ? null : new EditorPreviewStart
            {
                initializer = argument.initializer,
                initialState = [..argument.initialState],
                frameRate = argument.frameRate
            }
        };
        m_previews.Add(preview.id, preview);
        try
        {
            ScopedAssetLookup runtimeAssets = m_assets.ForScope(AssetDeploymentScope.Runtime);
            InputBackend? inputBackend = m_options.openInput?.Invoke(preview.viewportID, preview.resources);
            RuntimeSession session = preview.resources.Own(
                m_engine.CreateSession(new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Preview,
                    applicationID = "inno.editor.preview",
                    projectSettings = m_settings,
                    jobExecutionMode = RuntimeJobExecutionMode.WorkerPool,
                    discoverModules = m_options.execution is null,
                    randomSeed = argument.randomSeed,
                    createServices = owner => m_options.createServices(owner, inputBackend),
                    assetLookup = runtimeAssets,
                    referenceResolvers = [runtimeAssets]
                })
            );
            preview.session = session;
            if (m_options.execution is not null)
            {
                preview.presentationSuspension = session.scenes.SuspendLifecycle();
                InputModule input = session.modules.Get<InputModule>();
                preview.input = preview.resources.Own(new EditorExecutionInputBridge(input));
            }
            using IDisposable operation = m_engine.types.AcquireOperation("initialize an isolated preview");
            using SerializationGeneration serialization = m_engine.serialization.CaptureGeneration();
            SerializationContext serializationContext = m_assetSerializationContext.Create(m_assets);
            byte[] sceneBytes = serialization.Serialize(target, serializationContext);
            cancellationToken.ThrowIfCancellationRequested();
            using (IDisposable execution = session.EnterExecutionScope())
            using (var ui = new RuntimeUIScope(session))
            {
                GameScene scene = serialization.Deserialize<GameScene>(sceneBytes, serializationContext);
                session.scenes.LoadSceneAdditive(scene, initialize: candidate =>
                {
                    if (m_options.execution is null && argument.initializer != Guid.Empty)
                    {
                        EditorPreviewInitializer.Apply(m_engine, candidate, argument.initializer, argument.initialState);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                });
                cancellationToken.ThrowIfCancellationRequested();
                if (scene.isDestroyed || !session.scenes.loadedScenes.Contains(scene))
                {
                    throw new InvalidOperationException("The initializer must preserve its preview scene.");
                }
                preview.sceneReference = EditorObjectReference.Capture(scene);
                if (m_options.execution is { } services)
                {
                    if (m_execution is null)
                    {
                        m_execution = services.createSession();
                        m_execution.Prepare(scripting!.authoringCompilation!, new ScriptExecutionSceneSet(null, []));
                        if (synchronous)
                        {
                            m_execution.WaitForPreparation(cancellationToken);
                        }
                    }
                    if (!synchronous)
                    {
                        var start = new ScriptExecutionPreviewStart(
                            new ScriptExecutionSceneSet(scene.identity.persistentID, [sceneBytes]) { randomSeed = session.randomSeed },
                            argument.initializer,
                            argument.initialState
                        );
                        preview.start = new PendingStart(
                            start,
                            completion ?? new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously),
                            cancellationToken
                        );
                        return EditorActionResult.Pending(preview.start.completion.Task);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!m_execution.AdvancePublication().IsPublished())
                    {
                        throw new InvalidOperationException("The preview generation did not publish.");
                    }
                    // A scoped Play test owns the initial scene until its first step.
                    // Capture its setup edits before starting the isolated simulation.
                    preview.awaitingSetup = true;
                    preview.setup = new ScriptExecutionPreviewStart(
                        new ScriptExecutionSceneSet(scene.identity.persistentID, [sceneBytes]) { randomSeed = session.randomSeed }
                    );
                }
            }
            return Publish(preview);
        }
        catch (Exception failure)
        {
            preview.retiring = true;
            try
            {
                Retire(preview);
            }
            catch (Exception retirementFailure)
            {
                throw new AggregateException("Preview initialization and candidate retirement failed.", failure, retirementFailure);
            }
            if (failure is ArgumentException)
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, failure.Message);
            }
            throw;
        }
    }

    private void CompleteStart(
        Preview preview,
        PendingStart pending
    ) {
        try
        {
            pending.cancellationToken.ThrowIfCancellationRequested();
            if (!m_execution!.AdvancePublication().IsPublished())
            {
                return;
            }
            OpenWorker(preview, pending.request, pending.cancellationToken);
            pending.completion.SetResult(Publish(preview));
            preview.start = null;
        }
        catch (Exception failure)
        {
            EditorActionStatus status = pending.cancellationToken.IsCancellationRequested
                                        ? EditorActionStatus.Canceled
                                        : EditorActionStatus.Failed;
            pending.completion.TrySetResult(EditorActionResult.Failure(status, failure.Message));
            if (preview.presentation is not null) ReportRestartFailure(failure.Message);
            BeginRetire(preview);
        }
    }

    private void OpenTestWorker(
        Preview preview,
        GameScene scene,
        CancellationToken cancellationToken
    ) {
        using SerializationGeneration serialization = m_engine.serialization.CaptureGeneration();
        byte[] bytes = serialization.Serialize(scene, m_assetSerializationContext.Create(m_assets));
        var sceneSet = new ScriptExecutionSceneSet(scene.identity.persistentID, [bytes])
        {
            randomSeed = preview.session!.randomSeed
        };
        OpenWorker(preview, new ScriptExecutionPreviewStart(sceneSet), cancellationToken);
        preview.awaitingSetup = false;
    }

    private void OpenWorker(
        Preview preview,
        ScriptExecutionPreviewStart start,
        CancellationToken cancellationToken
    ) {
        preview.worker = preview.resources.Own(m_execution!.OpenPreview(start));
        preview.dirty = true;
        cancellationToken.ThrowIfCancellationRequested();
    }

    private EditorActionResult Publish(Preview preview)
    {
        RuntimeSession session = preview.session!;
        _ = preview.resources.Own(m_interactions.RegisterIdentityDomain(session.identities));
        if (m_interactions.TryGetModule(out IEditorPreviewWorlds? worlds))
        {
            _ = preview.resources.Own(worlds!.Register(session, () => RefreshPresentation(preview)));
        }
        if (preview.presentation is { width: > 0, height: > 0 } view)
        {
            preview.renderFailure = AttachRenderer(preview, view.width, view.height, default)?.message;
        }
        preview.published = true;
        return EditorActionResult.SuccessWithValues(
            new Dictionary<string, string> { ["previewID"] = preview.id.ToString("D", CultureInfo.InvariantCulture) },
            preview.sceneReference
        );
    }

    private EditorActionResult Step(
        Preview preview,
        int frames
    ) {
        for (int frame = 0; frame < frames; frame++)
        {
            Tick(preview, preview.stepDuration);
            if (preview.failure is not null)
            {
                return EditorActionResult.Failure(EditorActionStatus.Failed, preview.failure);
            }
        }
        return EditorActionResult.Success(preview.sceneReference);
    }

    private EditorActionResult? FindOwned(
        GameScene target,
        Guid clientID,
        out Preview? preview
    ) => FindOwned(EditorObjectReference.Capture(target), clientID, out preview);

    private EditorActionResult? FindOwned(
        EditorObjectReference target,
        Guid clientID,
        out Preview? preview
    ) {
        preview = m_previews.Values.FirstOrDefault(candidate => candidate.published && candidate.sceneReference == target);
        if (preview is null || preview.retiring)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The preview has retired.");
        }
        if (clientID == Guid.Empty || clientID != preview.clientID)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This preview belongs to another action client.");
        }
        return null;
    }

    private bool CanStart(GameScene scene)
        => !scene.isDestroyed && m_editing.scenes.loadedScenes.Contains(scene) && !IsPlaying();

    private bool SourceExists(EditorObjectReference source)
        => m_editing.scenes.loadedScenes.Any(scene => EditorObjectReference.Capture(scene) == source);

    private bool IsPlaying()
        => m_interactions.TryGetModule(out IEditorPlayMode? play) && play!.state != EditorPlayModeState.Editing;

    private void BeginRetire(Preview preview)
    {
        try
        {
            Retire(preview);
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            // The preview stays retiring and unreachable; OnUpdate completes retirement once owned work drains.
        }
    }

    private void Retire(Preview preview)
    {
        preview.retiring = true;
        if (preview.start is { } pending)
        {
            pending.completion.TrySetResult(
                EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The preview retired before publication.")
            );
            preview.start = null;
        }
        m_options.inputs?.ReportOutput(preview.viewportID, 0, 0, 0);
        preview.output = null;
        preview.viewportOutput = null;
        preview.capture?.Cancel(EditorActionStatus.TargetUnavailable, "The preview retired before its capture completed.");
        RetireCapture(preview);
        preview.renderer?.Release(preview.viewportID);
        preview.renderer = null;
        preview.resources.Dispose();
        preview.presentationSuspension?.Dispose();
        preview.presentationSuspension = null;
        m_previews.Remove(preview.id);
        if (m_previews.Count == 0 && m_documents.Count == 0)
        {
            _ = RetireDocuments(wait: false);
        }
    }

    private void RetireCapture(Preview preview)
    {
        if (preview.capture is not { } capture)
        {
            return;
        }
        capture.Dispose();
        // The result, not the retired job, keeps the PNG alive until the consumer takes or discards it.
        if (capture.completion.IsCompletedSuccessfully && capture.completion.Result.artifact is { } artifact && !artifact.bytes.IsEmpty)
        {
            m_captureHandoffs.Add((preview.clientID, new WeakReference<EditorActionArtifact>(artifact)));
        }
        preview.captureReceipt = (capture.state, capture.path, capture.failure);
        preview.capture = null;
        m_captureStagingBytes -= preview.captureStagingBytes;
        preview.captureStagingBytes = 0;
    }

    private (long hostBytes, long clientBytes) CaptureHandoffUsage(Guid clientID)
    {
        long hostBytes = 0;
        long clientBytes = 0;
        for (int index = m_captureHandoffs.Count - 1; index >= 0; index--)
        {
            (Guid owner, WeakReference<EditorActionArtifact> reference) = m_captureHandoffs[index];
            if (!reference.TryGetTarget(out EditorActionArtifact? artifact) || artifact.bytes.IsEmpty)
            {
                m_captureHandoffs.RemoveAt(index);
                continue;
            }
            hostBytes += artifact.byteCount;
            if (owner == clientID)
            {
                clientBytes += artifact.byteCount;
            }
        }
        return (hostBytes, clientBytes);
    }

    private void RetireAll()
    {
        foreach (Preview preview in m_previews.Values.ToArray())
        {
            Retire(preview);
        }
    }

    private void Stop()
    {
        m_accepting = false;
        foreach (WaitingStart request in m_waiting.ToArray())
        {
            CancelStart(request);
        }
        RetireAll();
        RetireDocuments();
        m_reloadRegistration?.Dispose();
        m_reloadRegistration = null;
        m_events?.Dispose();
        m_events = null;
    }

    private void EnsureQueryOwner()
    {
        if (!m_accepting || Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Preview queries require the active workspace owner thread.");
        }
    }

    private EditorActionResult? AttachRenderer(
        Preview preview,
        int requestedWidth,
        int requestedHeight,
        CancellationToken cancellationToken
    ) {
        GamePresentationSettings presentation = m_settings.Get<GamePresentationSettings>(GamePresentationSettings.settingID);
        int pixelWidth = requestedWidth == 0 ? presentation.referenceWidth : requestedWidth;
        int pixelHeight = requestedHeight == 0 ? presentation.referenceHeight : requestedHeight;
        if (pixelWidth is < 1 or > CAPTURE_MAX_DIMENSION || pixelHeight is < 1 or > CAPTURE_MAX_DIMENSION)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                "Preview dimensions must be zero for the project's Game presentation size or between one and 4096 pixels."
            );
        }
        if (!m_interactions.TryGetModule(out EditorRenderingModule? renderer))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The current host does not provide preview rendering.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        preview.renderer = renderer;
        if (preview.pixelWidth != pixelWidth || preview.pixelHeight != pixelHeight)
        {
            preview.image = null;
        }
        preview.pixelWidth = pixelWidth;
        preview.pixelHeight = pixelHeight;
        return null;
    }

    private string? UpdateOutput(
        Preview preview,
        ScriptExecutionPreview? initial = null,
        CancellationToken cancellationToken = default
    ) {
        try
        {
            EditorRenderingModule renderer = preview.renderer!;
            RefreshPresentation(preview);
            using IDisposable execution = preview.session!.EnterExecutionScope();
            using var ui = new RuntimeUIScope(preview.session);
            renderer.SetContentScope(preview.viewportID, m_sceneContentSource.CreateScope(preview.session.scenes));
            renderer.SetOutputInput(
                preview.viewportID,
                m_options.inputs?.GetOutputInput(
                    preview.viewportID,
                    preview.session.modules.Get<InputModule>().snapshot,
                    preview.pixelWidth,
                    preview.pixelHeight
                ) ?? RenderOutputInput.suspended
            );
            EditorViewportOutput output;
            if ((initial ?? preview.worker) is { } worker && !renderer.HasContributors(GAME))
            {
                if (preview.image is null)
                {
                    ScriptExecutionRenderedFrame? frame = worker.Render(preview.pixelWidth, preview.pixelHeight, cancellationToken);
                    if (frame is null)
                    {
                        throw new InvalidOperationException("No rendering-model contributor accepts the current viewport content.");
                    }
                    preview.image = renderer.CreateImage(preview.viewportID, frame.width, frame.height, frame.pixels.Span);
                }
                output = renderer.SubmitImage(preview.image);
            }
            else if (!renderer.TrySubmit(GAME, preview.viewportID, preview.pixelWidth, preview.pixelHeight, out output))
            {
                preview.output = null;
                preview.viewportOutput = null;
                m_options.inputs?.ReportOutput(preview.viewportID, 0, 0, 0);
                preview.renderFailure = renderer.GetCompositionError(preview.viewportID)
                                        ?? "No rendering contributor accepts this preview.";
            }
            if (output.generation != 0)
            {
                m_options.inputs?.ReportOutput(
                    preview.viewportID,
                    output.generation,
                    output.pixelWidth,
                    output.pixelHeight
                );
                preview.output = renderer.TryGetPreview(output, out EditorPreviewHandle handle) ? handle : null;
                preview.viewportOutput = output;
                preview.renderFailure = null;
            }
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            preview.renderFailure = exception.Message;
            preview.output = null;
            preview.viewportOutput = null;
            m_options.inputs?.ReportOutput(preview.viewportID, 0, 0, 0);
        }
        return preview.renderFailure;
    }

    private async Task<EditorPreviewSnapshot> CapturePreviewAsync(Preview preview)
    {
        Guid id = preview.sceneReference.persistentID;
        var snapshot = new EditorPreviewSnapshot(
            preview.id,
            preview.clientID,
            preview.source,
            preview.sceneReference,
            preview.paused,
            preview.retiring,
            preview.session!.identities.Get<GameScene>(id)?.name ?? string.Empty,
            preview.failure,
            preview.renderFailure,
            preview.output?.isValid == true,
            preview.capture?.state ?? preview.captureReceipt.state,
            preview.capture?.path ?? preview.captureReceipt.path,
            preview.capture is { } capture ? capture.failure : preview.captureReceipt.failure,
            preview.session.randomSeed,
            m_options.inputs?.GetOutputGeneration(preview.viewportID) ?? 0
        );
        if (preview.worker is not { } worker || !preview.dirty || preview.retiring || preview.failure is not null)
        {
            return snapshot;
        }
        preview.nameRead ??= worker.ReadPropertyAsync(id, nameof(GameScene.name)).AsTask();
        string json = await preview.nameRead.ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The preview scene is unavailable.");
        return snapshot with { name = System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? string.Empty };
    }

    private void RefreshPresentation(Preview preview)
    {
        if (preview.worker is not { } worker || !preview.dirty || preview.retiring)
        {
            return;
        }
        RuntimeSession session = preview.session!;
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = session.identities.Get<GameScene>(preview.sceneReference.persistentID)
                          ?? throw new InvalidOperationException("The preview presentation has retired.");
        try
        {
            session.scenes.RefreshPresentation(
                scene,
                worker.CaptureScene().Span,
                m_engine.serialization,
                m_assetSerializationContext.Create(m_assets)
            );
            preview.dirty = false;
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            preview.failure = failure.Message;
            preview.paused = true;
            throw;
        }
    }

    private void Tick(
        Preview preview,
        float deltaTime
    ) {
        try
        {
            RuntimeSession session = preview.session!;
            if (preview.worker is not { } worker)
            {
                using var ui = new RuntimeUIScope(session);
                session.Tick(deltaTime);
                preview.frameIndex++;
                return;
            }
            // Capture the viewport endpoint without running a second simulation in the presentation world.
            InputSnapshot snapshot = preview.input!.Capture(preview.frameIndex, deltaTime);
            worker.Advance(deltaTime, m_options.execution!.encodeInput(snapshot));
            preview.input.Apply(worker.textInput, m_execution!.active!.Value.generation);
            preview.image = null;
            preview.frameIndex++;
            preview.nameRead = null;
            preview.dirty = true;
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            preview.failure = exception.Message;
            preview.paused = true;
        }
    }

    private sealed class PlayTestWorld(
        EditorPreviewModule previews,
        Preview preview,
        GameScene isolatedScene,
        CancellationToken cancellationToken
    ) : IEditorPlayTestWorld
    {
        private bool m_active = true;

        /// <inheritdoc/>
        public GameScene scene
        {
            get
            {
                RequireActive();
                return isolatedScene;
            }
        }

        /// <inheritdoc/>
        public ulong outputGeneration
        {
            get
            {
                RequireActive();
                return preview.viewportOutput?.generation ?? 0;
            }
        }

        /// <inheritdoc/>
        public void Step(int frames)
        {
            RequireActive();
            if (frames is < 1 or > EditorFrameStep.MAX_FRAMES)
            {
                throw new ArgumentOutOfRangeException(nameof(frames));
            }
            if (preview.awaitingSetup)
            {
                cancellationToken.ThrowIfCancellationRequested();
                previews.OpenTestWorker(preview, isolatedScene, cancellationToken);
            }
            for (int index = 0; index < frames; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EditorActionResult result = previews.Step(isolatedScene, preview.clientID, 1);
                if (!result.succeeded)
                {
                    throw new InvalidOperationException(result.message);
                }
            }
            previews.RefreshPresentation(preview);
        }

        /// <inheritdoc/>
        public void Input(EditorRuntimeInput input)
        {
            RequireActive();
            ArgumentNullException.ThrowIfNull(input);
            EditorViewportInputs inputs = InputOwner();
            if (input.kind == EditorRuntimeInputKind.FocusRelease)
            {
                if (inputs.ReleaseVirtualFocus(preview.viewportID, preview.clientID)) return;
                throw new InvalidOperationException("The test preview does not own virtual focus.");
            }
            EditorViewportInputs.InputValidation validation = input.kind switch
            {
                EditorRuntimeInputKind.PointerMove
                    => inputs.ValidateVirtualPointer(preview.viewportID, input.outputGeneration, input.x, input.y),
                EditorRuntimeInputKind.Scroll when !float.IsFinite(input.x) || !float.IsFinite(input.y)
                    => EditorViewportInputs.InputValidation.NonFinitePointer,
                _ => inputs.ValidateVirtualInput(preview.viewportID, input.outputGeneration)
            };
            if (validation != EditorViewportInputs.InputValidation.Valid)
            {
                ulong currentGeneration = inputs.GetOutputGeneration(preview.viewportID);
                throw new InvalidOperationException(
                    validation switch
                    {
                        EditorViewportInputs.InputValidation.OutputUnavailable
                            => "The test preview output is not ready or no longer exists.",
                        EditorViewportInputs.InputValidation.StaleOutput
                            => $"The test preview output is stale; query again with generation {currentGeneration}.",
                        EditorViewportInputs.InputValidation.NonFinitePointer
                            => "Pointer coordinates and scroll offsets must be finite.",
                        EditorViewportInputs.InputValidation.PointerOutOfBounds
                            => "Pointer coordinates must lie within the current output pixel bounds.",
                        _ => throw new ArgumentOutOfRangeException(nameof(validation))
                    }
                );
            }
            bool delivered = input.kind switch
            {
                EditorRuntimeInputKind.FocusAcquire
                    => inputs.TryAcquireVirtualFocus(preview.viewportID, preview.clientID, input.outputGeneration),
                _ => inputs.OwnsVirtualFocus(preview.viewportID, preview.clientID)
                     && inputs.Deliver(
                         preview.viewportID,
                         preview.clientID,
                         input.outputGeneration,
                         InjectRuntimeInputAction.CreateEvent(input)
                     )
            };
            if (!delivered)
            {
                throw new InvalidOperationException(
                    "The test preview could not acquire virtual focus or deliver input."
                );
            }
        }

        internal void Retire() => m_active = false;

        private EditorViewportInputs InputOwner()
            => previews.inputs
               ?? throw new InvalidOperationException("The test preview has no input endpoint in this host.");

        private void RequireActive()
        {
            previews.EnsureQueryOwner();
            if (!m_active || preview.retiring)
            {
                throw new InvalidOperationException("The test Preview scope has ended.");
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed record PendingStart(
        ScriptExecutionPreviewStart request,
        TaskCompletionSource<EditorActionResult> completion,
        CancellationToken cancellationToken
    );

    private sealed record Presentation(
        Guid id,
        int width,
        int height
    );

    private sealed record WaitingStart(
        Guid clientID,
        EditorObjectReference source,
        EditorPreviewStart argument,
        Presentation? presentation,
        CancellationToken cancellationToken
    ) {
        internal TaskCompletionSource<EditorActionResult> completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Preview(
        Guid clientID,
        EditorObjectReference source,
        bool paused,
        int frameRate
    ) {
        private double m_fractionalFrames;

        internal required Guid id { get; init; }
        internal Presentation? presentation { get; init; }
        internal EditorPreviewStart? restart { get; init; }
        internal string viewportID => "inno.editor.preview." + id.ToString("N", CultureInfo.InvariantCulture);
        internal EditorRenderingModule? renderer { get; set; }
        internal EditorPreviewHandle? output { get; set; }
        internal EditorViewportOutput? viewportOutput { get; set; }
        internal EditorViewportComposition? image { get; set; }
        internal ScriptExecutionPreviewStart? setup { get; set; }
        internal EditorPreviewCaptureJob? capture { get; set; }
        internal (EditorPreviewCaptureState state, string? path, string? failure) captureReceipt { get; set; }
        internal long captureStagingBytes { get; set; }
        internal int pixelWidth { get; set; }
        internal int pixelHeight { get; set; }
        internal Guid clientID { get; } = clientID;
        internal EditorObjectReference source { get; } = source;
        internal LifetimeScope resources { get; } = new();
        internal RuntimeSession? session { get; set; }
        internal IDisposable? presentationSuspension { get; set; }
        internal PendingStart? start { get; set; }
        internal ScriptExecutionPreview? worker { get; set; }
        internal bool awaitingSetup { get; set; }
        internal bool dirty { get; set; }
        internal EditorExecutionInputBridge? input { get; set; }
        internal long frameIndex { get; set; }
        internal Task<string?>? nameRead { get; set; }
        internal EditorObjectReference sceneReference { get; set; }
        internal bool paused { get; set; } = paused;
        internal bool published { get; set; }
        internal bool retiring { get; set; }
        internal string? failure { get; set; }
        internal string? renderFailure { get; set; }
        internal float stepDuration => frameRate == 0 ? session!.options.fixedDeltaTime : 1f / frameRate;

        internal bool TryAdvance(
            float elapsed,
            out float deltaTime
        ) {
            deltaTime = elapsed;
            if (frameRate == 0)
            {
                return true;
            }

            // Preserve cadence across irregular Editor frames without building an unbounded queue of simulation work.
            m_fractionalFrames += (double)elapsed * frameRate;
            double due = Math.Floor(m_fractionalFrames);
            if (due < 1)
            {
                return false;
            }
            m_fractionalFrames -= due;
            deltaTime = (float)(due / frameRate);
            return true;
        }
    }

    private sealed class ReloadChange(EditorPreviewModule owner) : IGenerationChange
    {
        /// <inheritdoc/>
        public void PrepareForActivation() => owner.RetireForReload(true);

        /// <inheritdoc/>
        public void Apply() {}

        /// <inheritdoc/>
        public void Complete() {}

        /// <inheritdoc/>
        public void RollbackStructure() {}

        /// <inheritdoc/>
        public void RestorePreviousState() {}
    }
}
