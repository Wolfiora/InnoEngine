using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorModule("preview-sessions", order: 210)]
internal sealed class EditorPreviewModule(
    EngineHost engine,
    RuntimeSession editing,
    AssetPipeline assets,
    EditorPreviewOptions options,
    EditorReloadCoordinator reloads,
    EditorInteractions interactions,
    ProjectSettingsStore settings
) : EditorModule, IEditorPreviewSessions, IEditorReloadParticipant
{
    private readonly Dictionary<Guid, Preview> m_previews = [];
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private EventHub? m_events;
    private IDisposable? m_reloadRegistration;
    private bool m_accepting;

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
    public IReadOnlyList<EditorPreviewSnapshot> Capture()
    {
        EnsureQueryOwner();
        return m_previews.Values.Where(static preview => preview.published)
            .OrderBy(static preview => preview.id)
            .Select(static preview => new EditorPreviewSnapshot(
                preview.id,
                preview.clientID,
                preview.source,
                preview.sceneReference,
                preview.paused,
                preview.retiring,
                preview.session!.identities.Get<GameScene>(preview.sceneReference.persistentID)?.name ?? string.Empty,
                preview.failure,
                preview.renderFailure,
                preview.output?.isValid == true,
                preview.capture?.state ?? EditorPreviewCaptureState.None,
                preview.capture?.path,
                preview.capture?.failure,
                preview.session.randomSeed
            ))
            .ToArray();
    }

    /// <inheritdoc/>
    public IGenerationChange Capture(AssemblyReloadContext context) => new ReloadChange(this);

    /// <inheritdoc/>
    public void RefreshDiagnostics() {}

    internal EditorViewportInputs? inputs => options.inputs;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.maxSessions);
        ArgumentNullException.ThrowIfNull(options.createSubsystems);
        m_events = interactions.events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(message =>
        {
            foreach (Preview preview in m_previews.Values.Where(value => value.clientID == message.clientID).ToArray())
            {
                Retire(preview);
            }
        });
        m_reloadRegistration = reloads.Register(this);
        m_accepting = true;
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        bool playing = IsPlaying();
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
            else if (preview.published && !preview.paused && preview.failure is null)
            {
                Tick(preview, context.frame.deltaTime);
            }
            if (!preview.retiring && preview.published)
            {
                CompleteCapture(preview.capture);
            }
            if (!preview.retiring && preview.published && preview.renderer is not null)
            {
                _ = UpdateOutput(preview);
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context) => Stop();

    /// <inheritdoc/>
    protected override void OnDispose() => Stop();

    internal EditorActionResult Start(EditorActionContext<GameScene, EditorPreviewStart> context)
        => Start(context.target, context.clientID, context.argument, context.cancellationToken);

    internal EditorActionResult Start(
        GameScene target,
        Guid clientID,
        EditorPreviewStart argument,
        CancellationToken cancellationToken
    ) {
        if (!m_accepting || clientID == Guid.Empty || !CanStart(target))
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                "A preview requires an action client and a live editing scene while ordinary Play Mode is stopped."
            );
        }
        if (m_previews.Count >= options.maxSessions)
        {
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
        var preview = new Preview(clientID, EditorObjectReference.Capture(target), argument.paused);
        m_previews.Add(preview.id, preview);
        try
        {
            RuntimeSession session = preview.resources.Own(
                engine.CreateSession(new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Preview,
                    applicationID = "inno.editor.preview",
                    jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                    randomSeed = argument.randomSeed,
                    createSubsystems = owner => options.createSubsystems(owner, preview.resources, preview.viewportID),
                    referenceResolvers = [assets]
                })
            );
            preview.session = session;
            using IDisposable operation = engine.types.AcquireOperation("initialize an isolated preview");
            Type? initializerType = null;
            if (argument.initializer != Guid.Empty)
            {
                var reference = new TypeRef(argument.initializer);
                TypeCacheSnapshot types = engine.types.current;
                if (!engine.types.TryResolve(reference, out Type? type)
                    || !typeof(EditorPreviewInitializer).IsAssignableFrom(type) || !types.CanCreateInstance(reference)
                ) {
                    throw new ArgumentException("The initializer must be a constructible EditorPreviewInitializer.");
                }
                initializerType = type;
            }
            using SerializationGeneration serialization = engine.serialization.CaptureGeneration();
            SerializationContext serializationContext = AssetSerializationContext.Create(assets);
            byte[] sceneBytes = serialization.Serialize(target, serializationContext);
            cancellationToken.ThrowIfCancellationRequested();
            using (IDisposable execution = session.EnterExecutionScope())
            using (IDisposable? ui = RuntimeUIScope.Enter(session))
            {
                GameScene scene = serialization.Deserialize<GameScene>(sceneBytes, serializationContext);
                session.scenes.LoadSceneAdditive(scene, initialize: candidate =>
                {
                    if (initializerType is not null)
                    {
                        EditorPreviewInitializer initializer = (EditorPreviewInitializer)engine.types.current.CreateInstance(
                            initializerType
                        );
                        initializer.Apply(candidate, argument.initialState);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                });
                cancellationToken.ThrowIfCancellationRequested();
                if (scene.isDestroyed || !session.scenes.loadedScenes.Contains(scene))
                {
                    throw new InvalidOperationException("The initializer must preserve its preview scene.");
                }
                preview.sceneReference = EditorObjectReference.Capture(scene);
            }
            _ = preview.resources.Own(interactions.RegisterIdentityDomain(session.identities));
            if (interactions.TryGetModule(out IEditorRuntimeWorlds? worlds))
            {
                _ = preview.resources.Own(worlds!.Register(session));
            }
            preview.published = true;
            return EditorActionResult.SuccessWithValues(
                new Dictionary<string, string> { ["previewID"] = preview.id.ToString("D", CultureInfo.InvariantCulture) },
                preview.sceneReference
            );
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

    internal EditorActionResult Control(
        EditorActionContext<GameScene> context,
        string action
    ) {
        Preview? preview = m_previews.Values.FirstOrDefault(candidate => (
            candidate.published
            && candidate.sceneReference == EditorObjectReference.Capture(context.target)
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
        if (action == EditorPreviewActionIDs.C_STOP)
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
            case EditorPreviewActionIDs.C_PAUSE:
                preview.paused = true;
                break;
            case EditorPreviewActionIDs.C_RESUME:
                preview.paused = false;
                break;
            case EditorPreviewActionIDs.C_STEP:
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
        int frames,
        bool pause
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
        if (!preview.paused && !pause)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Pause the preview before requesting steps.");
        }
        preview.paused = true;
        return Step(preview, frames);
    }

    internal EditorActionResult Render(EditorActionContext<GameScene, EditorPreviewRender> context)
    {
        EditorActionResult? refusal = FindOwned(context.target, context.clientID, out Preview? preview);
        if (refusal is not null)
        {
            return refusal;
        }
        GamePresentationSettings presentation = settings.Get<GamePresentationSettings>(GamePresentationSettings.settingID);
        int pixelWidth = context.argument.pixelWidth == 0 ? presentation.referenceWidth : context.argument.pixelWidth;
        int pixelHeight = context.argument.pixelHeight == 0 ? presentation.referenceHeight : context.argument.pixelHeight;
        if (pixelWidth is < 1 or > 4096 || pixelHeight is < 1 or > 4096)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                "Preview dimensions must be zero for the project's Game presentation size or between one and 4096 pixels."
            );
        }
        if (!interactions.TryGetModule(out EditorRenderingModule? renderer))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The current host does not provide preview rendering.");
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        preview!.renderer = renderer;
        preview.pixelWidth = pixelWidth;
        preview.pixelHeight = pixelHeight;
        string? failure = UpdateOutput(preview);
        return failure is null
               ? EditorActionResult.Success(preview.sceneReference)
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
        if (preview.renderer is null || preview.viewportOutput is not EditorViewportOutput output)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Unavailable,
                preview.renderFailure
                ?? (preview.renderer is null
                    ? "Render the preview before capturing its output."
                    : "The rendered output is not ready yet; poll play/previews until outputReady is true.")
            );
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        var cancellation = new CancellationTokenSource();
        try
        {
            Task<RenderTextureReadbackResult> readback = preview.renderer.ReadAsync(output, cancellation.Token).AsTask();
            preview.capture = new PreviewCapture(Path.GetFullPath(path), readback, cancellation);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            cancellation.Dispose();
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, exception.Message);
        }
        return EditorActionResult.Success(preview.sceneReference);
    }

    internal EditorActionResult Stop(
        GameScene target,
        Guid clientID
    ) {
        EditorActionResult? refusal = FindOwned(target, clientID, out Preview? preview);
        if (refusal is not null)
        {
            return refusal;
        }
        BeginRetire(preview!);
        return EditorActionResult.Success();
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

    private EditorActionResult Step(
        Preview preview,
        int frames
    ) {
        for (int frame = 0; frame < frames; frame++)
        {
            Tick(preview, preview.session!.options.fixedDeltaTime);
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
    ) {
        preview = m_previews.Values.FirstOrDefault(candidate => (
            candidate.published
            && candidate.sceneReference == EditorObjectReference.Capture(target)
        ));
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
        => !scene.isDestroyed && editing.scenes.loadedScenes.Contains(scene) && !IsPlaying();

    private bool SourceExists(EditorObjectReference source)
        => editing.scenes.loadedScenes.Any(scene => EditorObjectReference.Capture(scene) == source);

    private bool IsPlaying()
        => interactions.TryGetModule(out IEditorPlayMode? play) && play!.state != EditorPlayModeState.Editing;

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
        preview.output = null;
        preview.viewportOutput = null;
        preview.capture?.Cancel();
        preview.renderer?.Release(preview.viewportID);
        preview.renderer = null;
        preview.resources.Dispose();
        m_previews.Remove(preview.id);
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
        RetireAll();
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

    private string? UpdateOutput(Preview preview)
    {
        try
        {
            EditorRenderingModule renderer = preview.renderer!;
            using IDisposable execution = preview.session!.EnterExecutionScope();
            using IDisposable? ui = RuntimeUIScope.Enter(preview.session);
            renderer.SetContentScope(preview.viewportID, SceneContentSource.CreateScope(preview.session.scenes));
            renderer.SetOutputInput(
                preview.viewportID,
                options.inputs?.GetOutputInput(
                    preview.viewportID,
                    preview.session.subsystems.GetRequiredSubsystem<InputRuntime>().snapshot,
                    preview.pixelWidth,
                    preview.pixelHeight
                ) ?? RenderOutputInput.suspended
            );
            if (!renderer.TrySubmit(
                new EditorViewportKindID("inno.editor.viewport.game"),
                preview.viewportID,
                preview.pixelWidth,
                preview.pixelHeight,
                out EditorViewportOutput output
            )) {
                preview.output = null;
                preview.viewportOutput = null;
                preview.renderFailure = renderer.GetCompositionError(preview.viewportID)
                                        ?? "No rendering contributor accepts this preview.";
            }
            else
            {
                preview.output = renderer.TryGetPreview(output, out EditorPreviewHandle handle) ? handle : null;
                preview.viewportOutput = preview.output is null ? null : output;
                preview.renderFailure = null;
            }
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            preview.renderFailure = exception.Message;
            preview.output = null;
            preview.viewportOutput = null;
        }
        return preview.renderFailure;
    }

    private static void CompleteCapture(PreviewCapture? capture)
    {
        if (capture is null || capture.state != EditorPreviewCaptureState.Pending || !capture.readback.IsCompleted)
        {
            return;
        }
        try
        {
            RenderTextureReadbackResult result = capture.readback.GetAwaiter().GetResult();
            Directory.CreateDirectory(Path.GetDirectoryName(capture.path)!);
            AtomicFile.WriteAllBytes(capture.path, EditorPreviewPng.Encode(result));
            capture.Complete(null);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            capture.Complete(exception.Message);
        }
    }

    private static void Tick(
        Preview preview,
        float deltaTime
    ) {
        try
        {
            using IDisposable? ui = RuntimeUIScope.Enter(preview.session!);
            preview.session!.Tick(deltaTime);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is null)
        {
            preview.failure = exception.Message;
            preview.paused = true;
        }
    }

    private sealed class Preview(
        Guid clientID,
        EditorObjectReference source,
        bool paused
    ) {
        internal Guid id { get; } = Guid.NewGuid();
        internal string viewportID => "inno.editor.preview." + id.ToString("N", CultureInfo.InvariantCulture);
        internal EditorRenderingModule? renderer { get; set; }
        internal EditorPreviewHandle? output { get; set; }
        internal EditorViewportOutput? viewportOutput { get; set; }
        internal PreviewCapture? capture { get; set; }
        internal int pixelWidth { get; set; }
        internal int pixelHeight { get; set; }
        internal Guid clientID { get; } = clientID;
        internal EditorObjectReference source { get; } = source;
        internal LifetimeScope resources { get; } = new();
        internal RuntimeSession? session { get; set; }
        internal EditorObjectReference sceneReference { get; set; }
        internal bool paused { get; set; } = paused;
        internal bool published { get; set; }
        internal bool retiring { get; set; }
        internal string? failure { get; set; }
        internal string? renderFailure { get; set; }
    }

    private sealed class PreviewCapture(
        string path,
        Task<RenderTextureReadbackResult> readback,
        CancellationTokenSource cancellation
    ) {
        internal string path { get; } = path;
        internal Task<RenderTextureReadbackResult> readback { get; } = readback;
        internal EditorPreviewCaptureState state { get; private set; } = EditorPreviewCaptureState.Pending;
        internal string? failure { get; private set; }

        internal void Complete(string? reason)
        {
            state = reason is null ? EditorPreviewCaptureState.Completed : EditorPreviewCaptureState.Failed;
            failure = reason;
            cancellation.Dispose();
        }

        internal void Cancel()
        {
            if (state != EditorPreviewCaptureState.Pending)
            {
                return;
            }
            cancellation.Cancel();
            Complete("The preview retired before its capture completed.");
        }
    }

    private sealed class ReloadChange(EditorPreviewModule owner) : IGenerationChange
    {
        /// <inheritdoc/>
        public void PrepareForActivation() => owner.RetireAll();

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
