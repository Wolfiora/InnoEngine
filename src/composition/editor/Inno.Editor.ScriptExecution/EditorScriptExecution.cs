using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Presentation;
using Inno.Adapter.Storage;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Content;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Engine.Default;
using Inno.Extensibility.Modules;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.Storage.Runtime;
using Inno.UI;
using Inno.UI.Runtime;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Composes the shipped Editor entry's headless script execution role.
/// </summary>
/// <param name="animation">
/// Optional checkpoint implementation. By default the worker uses each world's Animation module.
/// </param>
public sealed class EditorScriptExecution(IExecutionAnimationSnapshot? animation = null)
{
    /// <summary>
    /// Gets the private argument that selects this role before any desktop initialization.
    /// </summary>
    public const string WORKER_ARGUMENT = ScriptExecutionWorker.ARGUMENT;

    private readonly ContentPackReader m_contentPackReader = new();
    private readonly RuntimeProjectSettings m_projectSettings = new();

    private readonly EditorValueCodec m_editorValueCodec = new();
    private readonly ScriptExecutionFrame m_frames = new();

    /// <summary>
    /// Serves a single generation of the launch-selected project using the shipped Editor's engine contracts.
    /// </summary>
    /// <param name="productBuildID">
    /// The shipped Editor entry's build identity.
    /// </param>
    /// <param name="projectDirectory">
    /// The project directory selected by the launching Editor.
    /// </param>
    /// <param name="createHost">
    /// Creates the worker-local engine host and catalog participants.
    /// </param>
    /// <param name="createModuleSource">
    /// Binds module declarations to artifacts in the verified directory.
    /// </param>
    /// <param name="createRendering">
    /// The explicit platform factory for a worker-owned offscreen device and its composition programs.
    /// </param>
    /// <param name="createPresentation">
    /// Creates the generation-owned interactive surface. The authenticated channel carries optional platform offers.
    /// Preparation and completion run on the worker thread.
    /// </param>
    /// <param name="createPlayAudio">
    /// Composes session audio in the Play, Preview and audition workers. Non-audio execution hosts may omit it.
    /// </param>
    /// <param name="createUI">
    /// Creates the UI backend owned by each isolated Play or Preview session.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the private worker role.
    /// </param>
    public void Run(
        Guid productBuildID,
        string projectDirectory,
        Func<EngineHost> createHost,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        Func<(IRenderDevice device, IRenderLayerCompositionProgramProvider programs)>? createRendering = null,
        Func<ScriptExecutionIdentity, (int width, int height), ScriptExecutionChannel, ExecutionPresentationDevice>?
            createPresentation = null,
        Func<RuntimeSession, AudioProjectSettings, AudioBackend>? createPlayAudio = null,
        Func<IUIBackend>? createUI = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(createHost);
        var worker = new ScriptExecutionWorker();
        worker.Run(productBuildID, Serve, cancellationToken);

        void Serve(
            ScriptExecutionIdentity identity,
            ScriptExecutionChannel channel,
            ScriptExecutionChannel recovery,
            CancellationToken cancellationToken
        ) {
            using EngineHost host = createHost();
            using DiagnosticLogSink? audioDiagnostics = createPlayAudio is null
                                                        ? null
                                                        : new DiagnosticLogSink(host.diagnostics, host.logs);
            if (createPlayAudio is not null)
            {
                host.logs.RegisterSink(new ConsoleLogSink(useColors: false));
            }
            IExecutionAnimationSnapshot playback = animation ?? new ExecutionAnimationSnapshot(host.serialization);
            var animationContext = new AnimationExecutionContext();
            (string path, string fingerprint)? contentPack = worker.LoadCompilation(
                channel,
                projectDirectory,
                host.modules,
                createModuleSource,
                cancellationToken
            );
            var preparationJournal = new ScriptExecutionSceneJournal();
            var captureJournal = new ScriptExecutionSceneJournal();
            var recoveryJournal = new ScriptExecutionSceneJournal();
            using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task pendingRecovery = Task.CompletedTask;
            ScriptExecutionSceneSet? sceneSet = ScriptExecutionSceneSet.ReceiveAsync(channel, preparationJournal, cancellationToken)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (sceneSet is null)
            {
                return;
            }
            using PackContentStore? content = contentPack is { } pack
                                              ? OpenContent(pack.path, pack.fingerprint, host, cancellationToken)
                                              : null;
            IReadOnlyList<ProjectSettingsContributor> contributors = [];
            if (content is not null)
            {
                contributors = m_projectSettings.ReadPlayContributors(content, host.serialization);
            }
            var audioOutput = new AudioOutput();
            var renderOutput = new RenderOutput();
            if (sceneSet.audioOnly)
            {
                if (createPlayAudio is null || content is null)
                {
                    throw new InvalidDataException("An audition worker requires audio composition and a runtime pack.");
                }
                using RuntimeSession audition = host.CreateSession(new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Preview,
                    contentStore = content,
                    discoverModules = false,
                    createProjectSettings = CreateProjectSettings,
                    createServices = session => [CreateContent(session), .. CreateAudioServices(session)]
                });
                ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
                ServeAudition(audition, channel, cancellationToken);
                return;
            }
            var input = new FrameInputBackend();
            using RuntimeSession world = CreateWorld(RuntimeSessionKind.Play, input, sceneSet.randomSeed);
            using GameHud? hud = world.modules.TryGet(out UIModule? _) ? new GameHud(world) : null;
            var previews = new Dictionary<Guid, (RuntimeSession session, FrameInputBackend input, GameHud? hud)>();
            using RuntimeScenePreparation preparation = world.BeginScenePreparation();
            Restore(sceneSet);
            EditorExecutionRendering? rendering = null;
            RuntimeSession? editing = null;
            RuntimeScenePreparation? documentPreparation = null;
            var documentJournal = new ScriptExecutionSceneJournal();
            Guid documentID = Guid.NewGuid();
            ScriptExecutionViewports requestedViewports = sceneSet.viewports;
            (int width, int height)? captureSize = null;
            var control = new ScriptExecutionControl(identity);
            var sceneEdits = new WorkerSceneEdits(world, host.types, identity, host.serialization, m_editorValueCodec);
            ScriptExecutionHierarchy? previousHierarchy = null;
            int targetRate = GameTimeSettings.DEFAULT_RATE;
            if (content is not null)
            {
                using IDisposable scope = world.EnterExecutionScope();
                targetRate = Settings.Get<GameTimeSettings>(GameTimeSettings.settingID).targetFrameRate;
            }
            var clock = new PlayClock(1d / targetRate);
            Stopwatch presentationClock = Stopwatch.StartNew();
            float presentationDelta = 0;
            bool running = false;
            bool interactive = false;
            long frameNumber = 0;
            ScriptExecutionViewports presentedViewports = default;
            List<(GameScene scene, ulong revision)> hierarchy = [];
            GameScene? activeScene = null;
            _ = UpdateHierarchy();
            try
            {
                AcknowledgePreparation();
                try
                {
                    ServeFrames();
                }
                finally
                {
                    lifetime.Cancel();
                    try
                    {
                        pendingRecovery.GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException) when (pendingRecovery.IsCanceled)
                    {
                        // An interrupted recovery transfer is never committed.
                    }
                }
            }
            catch (Exception failure) when (failure is not (IOException or OperationCanceledException))
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                string reason = failure.GetBaseException().Message;
                channel.WriteFailureAsync(reason, deadline.Token).AsTask().GetAwaiter().GetResult();
                throw;
            }
            finally
            {
                rendering?.Dispose();
                documentPreparation?.Dispose();
                editing?.Dispose();
                foreach (var preview in previews.Values)
                {
                    RetirePreview(preview.session, preview.hud);
                }
                UnloadScenes(world);
            }

            void RetirePreview(
                RuntimeSession session,
                GameHud? overlay = null
            ) {
                using (session)
                using (overlay)
                {
                    UnloadScenes(session);
                }
            }

            void UnloadScenes(RuntimeSession session)
            {
                // Destruction callbacks can stop playback and release UI documents before their modules retire.
                using IDisposable execution = session.EnterExecutionScope();
                using IDisposable animations = animationContext.EnterScope(session.modules.Get<AnimationModule>());
                using IDisposable? audio = session.modules.TryGet(out AudioModule? output) ? output.EnterExecutionScope() : null;
                using IDisposable? ui = session.modules.TryGet(out UIModule? documents) ? documents.EnterExecutionScope() : null;
                session.scenes.UnloadAllScenes();
            }

            RuntimeContent CreateContent(RuntimeSession session)
                => new(
                    content is null ? new EmptyAssetArtifactLookup() : session.assets,
                    () => new SceneContentSource().CreateScope(session.scenes)
                );

            IReadOnlyList<object> CreateAudioServices(RuntimeSession session)
            {
                if (createPlayAudio is null)
                {
                    throw new InvalidOperationException("Audio composition is unavailable in this worker.");
                }
                return
                [
                    RuntimeModuleFactory.For<AudioModule>(),
                    audioOutput,
                    createPlayAudio(session, Settings.Get<AudioProjectSettings>(AudioProjectSettings.settingID))
                ];
            }

            RuntimeSession CreateWorld(
                RuntimeSessionKind kind,
                FrameInputBackend inputBackend,
                int? seed
            ) => host.CreateSession(new RuntimeSessionOptions
            {
                kind = kind,
                discoverModules = kind != RuntimeSessionKind.Edit,
                contentStore = content,
                randomSeed = seed,
                createProjectSettings = content is null ? null : CreateProjectSettings,
                createServices = session =>
                {
                    List<object> services =
                    [
                        RuntimeModuleFactory.For<InputModule>(),
                        RuntimeModuleFactory.For<AnimationModule>(),
                        RuntimeModuleFactory.For<RenderModule>(),
                        renderOutput,
                        new InputBackend(
                            () => inputBackend,
                            content is null ? null : Settings.Get<InputProjectSettings>(InputProjectSettings.settingID).profile
                        ),
                        DefaultEngine.CreateAnimationOptions(session, host)
                    ];
                    if (createUI is not null || createPlayAudio is not null)
                    {
                        services.Add(CreateContent(session));
                    }
                    if (createUI is not null)
                    {
                        services.Add(RuntimeModuleFactory.For<UIModule>());
                        services.Add(createUI());
                    }
                    if (kind is RuntimeSessionKind.Play or RuntimeSessionKind.Preview)
                    {
                        services.Add(RuntimeModuleFactory.For<StorageModule>());
                        services.Add(new TransientApplicationStorage());
                    }
                    if (createPlayAudio is not null && kind != RuntimeSessionKind.Edit)
                    {
                        services.AddRange(CreateAudioServices(session));
                    }
                    return services;
                }
            });

            void RenderDocument(
                ReadOnlyMemory<byte> description,
                (int width, int height) size
            ) {
                ScriptExecutionSceneSet snapshot = ScriptExecutionSceneSet.ReceiveAsync(channel, documentJournal, cancellationToken)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult() ?? throw new EndOfStreamException("Missing document scene set.");
                ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
                var document = new EditorDocumentView();
                ScriptExecutionRenderedFrame? image = null;
                string? error = null;
                try
                {
                    document.Read(description.Span);
                    if (interactive || createRendering is null)
                    {
                        throw new InvalidOperationException("Document rendering requires an offscreen preview device.");
                    }
                    editing ??= CreateWorld(RuntimeSessionKind.Edit, new FrameInputBackend(), null);
                    documentPreparation ??= editing.BeginScenePreparation();
                    using IDisposable editScope = editing.EnterExecutionScope();
                    using var inputs = new AuthoringAssetScope(host.types, host.serialization, editing.assets, ReadInput);
                    bool asset = !document.asset.IsEmpty;
                    using var diagnostics = new DiagnosticHub();
                    using DiagnosticReporter reporter = diagnostics.CreateReporter(
                        new Inno.Core.Diagnostics.DiagnosticSource("inno.editor.preview", "Document preview")
                    );
                    EditorViewportLayer? layer = null;
                    if (asset)
                    {
                        layer = new EditorShaderDocuments().Prepare(
                            document,
                            host.types,
                            host.serialization,
                            new AssetSerializationContext().Create(inputs),
                            reporter,
                            size
                        );
                    }
                    else
                    {
                        documentPreparation.Restore(snapshot.scenes, snapshot.activeSceneID, sameDeployment: true);
                    }
                    if (!asset || layer is not null)
                    {
                        PrepareRendering(present: false, size);
                        image = rendering!.RenderPreview(editing, documentID, size, document, layer, null, cancellationToken);
                        if (image is null)
                        {
                            error = "No rendering-model contributor produced an image for the current document.";
                        }
                        error = diagnostics.Capture()
                            .SelectMany(static report => report.diagnostics)
                            .Select(static item => item.message)
                            .FirstOrDefault() ?? error;
                    }
                }
                catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
                {
                    documentPreparation?.Dispose();
                    documentPreparation = null;
                    editing?.Dispose();
                    editing = null;
                    error = failure.Message[..Math.Min(4096, failure.Message.Length)];
                }
                m_frames.ReplyDocumentAsync(channel, document.Encode(error), cancellationToken).AsTask().GetAwaiter().GetResult();
                m_frames.ReplyWithOutputAsync(channel, image, null, changed: false, cancellationToken).AsTask().GetAwaiter().GetResult();

                AuthoringDependency? ReadInput(
                    Guid id,
                    string path
                ) {
                    ReadOnlyMemory<byte> bytes = m_frames.ReadDocumentInputAsync(channel, id, path, cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                    return new AuthoringInputCodec().Decode(bytes.Span);
                }
            }

            ScriptExecutionWorldState? OpenPreview(Guid id)
            {
                ScriptExecutionPreviewStart start = ScriptExecutionPreviewStart.ReceiveAsync(channel, cancellationToken)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                if (previews.Count >= ScriptExecutionFrame.PREVIEW_LIMIT || previews.ContainsKey(id))
                {
                    return null;
                }
                var backend = new FrameInputBackend();
                RuntimeSession candidate = CreateWorld(RuntimeSessionKind.Preview, backend, start.scene.randomSeed);
                try
                {
                    using IDisposable animations = animationContext.EnterScope(candidate.modules.Get<AnimationModule>());
                    using IDisposable? audio = candidate.modules.TryGet(out AudioModule? previewAudio)
                                               ? previewAudio.EnterExecutionScope()
                                               : null;
                    using IDisposable? ui = candidate.modules.TryGet(out UIModule? previewUI)
                                            ? previewUI.EnterExecutionScope()
                                            : null;
                    candidate.RestoreSceneSet(
                        start.scene.scenes,
                        start.scene.activeSceneID,
                        initialize: start.initializer == Guid.Empty
                                    ? null
                                    : scene => EditorPreviewInitializer.Apply(host, scene, start.initializer, start.initialState)
                    );
                    ScriptExecutionWorldState? state = ReadWorldState(candidate);
                    if (state is not null && state.sceneIDs.Count == 1)
                    {
                        GameHud? overlay = candidate.modules.TryGet(out UIModule? _) ? new GameHud(candidate) : null;
                        previews.Add(id, (candidate, backend, overlay));
                        return state;
                    }
                    return null;
                }
                catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // Project initializers can throw arbitrary exceptions. Keep sibling worlds available.
                    return null;
                }
                finally
                {
                    if (!previews.ContainsKey(id))
                    {
                        RetirePreview(candidate);
                    }
                }
            }

            void ServePreview(Guid id)
            {
                if (!previews.TryGetValue(id, out var preview))
                {
                    throw new InvalidDataException("The addressed preview is unavailable.");
                }
                if (m_frames.ReceiveAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult() is not { } operation)
                {
                    throw new EndOfStreamException("The Editor closed during a preview request.");
                }
                switch (operation.command)
                {
                    case ScriptExecutionWorldCommand.Capture:
                        ReplyCapture(preview.session, default);
                        break;
                    case ScriptExecutionWorldCommand.ReadState:
                        ReplyState(ReadWorldState(preview.session));
                        break;
                    case ScriptExecutionWorldCommand.ReadPage:
                        ReplyPage(preview.session, operation.input);
                        break;
                    case ScriptExecutionWorldCommand.ReadProperty:
                        ReplyProperty(preview.session, operation.input);
                        break;
                    case ScriptExecutionWorldCommand.RenderPreview:
                        ScriptExecutionRenderedFrame? image = null;
                        if (!interactive && createRendering is not null)
                        {
                            PrepareRendering(present: false, operation.size);
                            (int width, int height) size = operation.size;
                            preview.hud?.Resize(new RenderViewport(0, 0, size.width, size.height));
                            image = rendering?.RenderPreview(preview.session, id, size, null, null, preview.hud, cancellationToken);
                        }
                        m_frames.ReplyWithOutputAsync(channel, image, null, changed: false, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        break;
                    case ScriptExecutionWorldCommand.Advance:
                        Tick(preview.session, preview.input, operation.input, operation.deltaTime);
                        m_frames.ReplyWithOutputAsync(channel, null, preview.input.textInput, changed: false, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        break;
                    default:
                        throw new InvalidDataException("The command cannot target a preview.");
                }
            }

            void ReplyState(ScriptExecutionWorldState? state)
                => m_frames.ReplyToStateAsync(channel, state, cancellationToken).AsTask().GetAwaiter().GetResult();

            void ReplyCapture(
                RuntimeSession session,
                ScriptExecutionViewports viewports,
                bool sameDeployment = false
            ) {
                bool isPlay = session == world;
                ReplyCaptureAsync(
                    session,
                    viewports,
                    isPlay ? input : null,
                    playback,
                    isPlay && !running,
                    channel,
                    isPlay ? captureJournal : null,
                    background: false,
                    sameDeployment,
                    cancellationToken
                ).GetAwaiter().GetResult();
            }

            void ReplyPage(
                RuntimeSession session,
                ReadOnlyMemory<byte> request
            ) {
                (ScriptExecutionPage page, int offset, int count) = m_frames.DecodePageRequest(request);
                string? json = null;
                try
                {
                    if (page == ScriptExecutionPage.Modules)
                    {
                        json = JsonSerializer.Serialize(session.DescribeModules().Skip(offset).Take(count).ToArray());
                    }
                    else if (page == ScriptExecutionPage.InputMonitor)
                    {
                        InputModule module = session.modules.Get<InputModule>();
                        InputSnapshot raw = module.snapshot;
                        InputActionFrame actions = module.actions;
                        var readings = new Dictionary<string, EditorInputActionReading>(StringComparer.Ordinal);
                        foreach ((string id, InputActionState state) in actions.actions)
                        {
                            readings.Add(
                                id,
                                new EditorInputActionReading(
                                    state.kind,
                                    state.value.x,
                                    state.value.y,
                                    state.pressed,
                                    state.released
                                )
                            );
                        }
                        var devices = new EditorInputDeviceReading[raw.devices.Count];
                        for (int index = 0; index < devices.Length; index++)
                        {
                            InputDeviceState state = raw.devices[index];
                            devices[index] = new EditorInputDeviceReading(state.instance.runtimeID, state.typeID, state.controls);
                        }
                        json = JsonSerializer.Serialize(
                            new EditorInputMonitor(
                                raw.frameIndex,
                                raw.keysPressed,
                                raw.mouseButtonsPressed,
                                raw.mousePosition.x,
                                raw.mousePosition.y,
                                devices,
                                readings,
                                actions.edges,
                                actions.diagnostics
                            )
                        );
                    }
                    else if (page == ScriptExecutionPage.UIElements
                             && session.modules.TryGet(out IUIInspection? inspection)
                             && inspection.ReadElements(offset, count) is { } elements
                    ) {
                        json = JsonSerializer.Serialize(elements);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or JsonException)
                {
                    // A failed inspection must not retire the running world.
                    json = null;
                }
                m_frames.ReplyWithJsonAsync(channel, json, cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            void ReplyProperty(
                RuntimeSession session,
                ReadOnlyMemory<byte> request
            ) {
                (Guid target, string name) = m_frames.DecodePropertyRequest(request);
                string? json = ReadProperty(host, session, target, name);
                m_frames.ReplyWithJsonAsync(channel, json, cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            void Tick(
                RuntimeSession session,
                FrameInputBackend backend,
                ReadOnlyMemory<byte> snapshot,
                float deltaTime
            ) {
                backend.pending = snapshot;
                try
                {
                    presentationDelta = (float)presentationClock.Elapsed.TotalSeconds;
                    presentationClock.Restart();
                    using IDisposable? graphics = rendering?.EnterExecutionScope();
                    session.Tick(deltaTime);
                }
                finally
                {
                    backend.pending = default;
                }
            }

            void PrepareRendering(
                bool present,
                (int width, int height)? previewSize = null
            ) {
                if ((present ? requestedViewports.game ?? requestedViewports.scene : previewSize ?? captureSize) is not { } size)
                {
                    return;
                }
                if (rendering is not null && interactive != present)
                {
                    rendering.Dispose();
                    rendering = null;
                    presentedViewports = default;
                }
                interactive = present;
                if (rendering is not null)
                {
                    return;
                }
                if (present && createPresentation is not null)
                {
                    ExecutionPresentationDevice presentation = createPresentation(identity, size, channel);
                    rendering = new EditorExecutionRendering(
                        identity,
                        host,
                        world,
                        content,
                        presentation.device,
                        presentation.programs,
                        size,
                        renderOutput,
                        hud,
                        () => presentationDelta,
                        presentation.openOutput
                    );
                }
                else if (!present && createRendering is not null)
                {
                    (IRenderDevice device, IRenderLayerCompositionProgramProvider programs) = createRendering();
                    rendering = new EditorExecutionRendering(
                        identity,
                        host,
                        world,
                        content,
                        device,
                        programs,
                        size,
                        renderOutput,
                        hud,
                        () => presentationDelta
                    );
                }
            }

            ProjectSettingsStore CreateProjectSettings(RuntimeSession session)
                => m_projectSettings.Open(
                    content!,
                    host,
                    ProjectID.FromName(new DirectoryInfo(projectDirectory).Name),
                    new AssetSerializationContext().Create(session.assets),
                    contributors
                );

            void Restore(ScriptExecutionSceneSet snapshot)
            {
                if (TryRestore(snapshot) is { } diagnostic)
                {
                    throw new InvalidDataException(diagnostic);
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            string? TryRestore(ScriptExecutionSceneSet snapshot)
            {
                try
                {
                    using IDisposable animations = animationContext.EnterScope(world.modules.Get<AnimationModule>());
                    using IDisposable? audio = world.modules.TryGet(out AudioModule? playAudio)
                                               ? playAudio.EnterExecutionScope()
                                               : null;
                    using IDisposable? ui = world.modules.TryGet(out UIModule? playUI)
                                            ? playUI.EnterExecutionScope()
                                            : null;
                    preparation.Restore(snapshot.scenes, snapshot.activeSceneID, snapshot.isRecovery);
                    if (!snapshot.simulationState.IsEmpty)
                    {
                        world.RestoreSimulationState(snapshot.simulationState.Span);
                        input.Restore(snapshot.inputState);
                        playback.Restore(world, snapshot.animationState);
                    }
                    return null;
                }
                catch (Exception failure)
                {
                    // Script exception stacks can pin the collectible generation during host disposal.
                    return $"The prepared scene set could not be restored: {failure}";
                }
            }

            void AcknowledgePreparation()
            {
                presentedViewports = default;
                if (requestedViewports != default)
                {
                    // Render the suspended checkpoint without ticking scripts or consuming input. A refresh
                    // can change visible data even when the paused simulation frame has not advanced.
                    PrepareRendering(present: true);
                    if (rendering is null)
                    {
                        throw new InvalidOperationException("The visible Play generation requires a presentation device.");
                    }
                    presentedViewports = rendering.PresentCheckpoint(world, ReadFrame(), requestedViewports, cancellationToken);
                }
                ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            bool UpdateHierarchy()
            {
                IReadOnlyList<GameScene> scenes = world.scenes.loadedScenes;
                bool changed = activeScene != world.scenes.activeScene || scenes.Count != hierarchy.Count;
                activeScene = world.scenes.activeScene;
                if (scenes.Count > ScriptExecutionSceneSet.SCENE_LIMIT)
                {
                    hierarchy.Clear();
                    return true;
                }
                if (changed)
                {
                    hierarchy.Clear();
                }
                for (int index = 0; index < scenes.Count; index++)
                {
                    GameScene scene = scenes[index];
                    (GameScene scene, ulong revision) current = (scene, scene.presentationRevision);
                    if (index == hierarchy.Count)
                    {
                        hierarchy.Add(current);
                    }
                    else if (hierarchy[index] != current)
                    {
                        changed = true;
                        hierarchy[index] = current;
                    }
                }
                return changed;
            }

            long ReadFrame()
            {
                using IDisposable scope = world.EnterExecutionScope();
                return Time.frameCount;
            }

            void AdvancePlay(
                ReadOnlyMemory<byte> snapshot,
                bool retainHeld = true,
                ScriptExecutionSceneNavigation sceneNavigation = default
            ) {
                input.retainHeld = retainHeld;
                float deltaTime = running ? clock.Advance() : world.options.fixedDeltaTime;
                bool creatingOutput = rendering is null && requestedViewports != default;
                PrepareRendering(present: true);
                if (running && creatingOutput)
                {
                    // Initial device and shader creation is not simulation time.
                    clock.Resume();
                }
                hud?.Resize(requestedViewports.game is { } area ? new RenderViewport(0, 0, area.width, area.height) : null);
                Tick(world, input, snapshot, deltaTime);
                rendering?.NavigateScene(sceneNavigation);
                presentedViewports = rendering?.Present(world, ReadFrame(), requestedViewports, presentedViewports) ?? default;
            }

            void HandleControl(ReadOnlyMemory<byte> message)
            {
                (
                    ScriptExecutionOperation operation,
                    int frames,
                    ReadOnlyMemory<byte> sample,
                    ScriptExecutionViewports viewports,
                    ScriptExecutionSceneNavigation sceneNavigation
                ) = control.Admit(message);
                bool presentationPending = false;
                switch (operation)
                {
                    case ScriptExecutionOperation.Resume:
                        running = true;
                        clock.Resume();
                        break;
                    case ScriptExecutionOperation.Pause:
                        running = false;
                        break;
                    case ScriptExecutionOperation.PreviewProperties when !running:
                    case ScriptExecutionOperation.Present when !running:
                        requestedViewports = viewports;
                        PrepareRendering(present: true);
                        rendering?.NavigateScene(sceneNavigation);
                        if (operation == ScriptExecutionOperation.PreviewProperties)
                        {
                            sceneEdits.PreviewProperties(sample.Span, Present);
                        }
                        else
                        {
                            Present();
                        }
                        break;

                        void Present()
                            => presentedViewports = rendering?.RefreshPaused(
                                world,
                                ReadFrame(),
                                requestedViewports,
                                presentedViewports,
                                out presentationPending
                            ) ?? default;
                    case ScriptExecutionOperation.Step when !running:
                        requestedViewports = viewports;
                        for (int index = 0; index < frames; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AdvancePlay(index == 0 ? sample : default, retainHeld: index > 0);
                        }
                        break;
                    case ScriptExecutionOperation.SampleAndCapture when running:
                    case ScriptExecutionOperation.Sample when running:
                        requestedViewports = viewports;
                        // Consume the sample once, at the next worker deadline. The Editor never waits for it in Tick.
                        clock.WaitForDeadline(null, cancellationToken);
                        AdvancePlay(sample, sceneNavigation: sceneNavigation);
                        break;
                    default:
                        throw new InvalidDataException("The requested barrier conflicts with the Play clock.");
                }
                var receipt = new ScriptExecutionReceipt(
                    ReadFrame(),
                    UpdateHierarchy(),
                    presentedViewports,
                    input.textInput,
                    presentationPending
                );
                control.ReplyAsync(channel, receipt, cancellationToken).AsTask().GetAwaiter().GetResult();
                if (operation == ScriptExecutionOperation.SampleAndCapture)
                {
                    // A new request can only follow receipt of the previous recovery on this generation.
                    pendingRecovery.GetAwaiter().GetResult();
                    pendingRecovery = ReplyCaptureAsync(
                        world,
                        presentedViewports,
                        input,
                        playback,
                        clockStopped: false,
                        recovery,
                        recoveryJournal,
                        background: true,
                        sameDeployment: true,
                        lifetime.Token
                    );
                }
            }

            void ServeFrames()
            {
                System.Collections.Immutable.ImmutableArray<ScriptExecutionModuleInfo> ReadSchedule()
                    => [
                    ..world.DescribeModules().Select(row => new ScriptExecutionModuleInfo(
                        row.id,
                        row.name,
                        row.typeName,
                        row.assembly,
                        row.source,
                        row.status,
                        row.owner,
                        row.position,
                        row.dependencies,
                        row.isModule
                    ))
                ];
                while (true)
                {
                    Task<(
                        ScriptExecutionWorldCommand command,
                        float deltaTime,
                        ReadOnlyMemory<byte> input,
                        (int width, int height) size
                    )?> pending = m_frames.ReceiveAsync(channel, cancellationToken).AsTask();
                    while (running && clock.WaitForDeadline(pending, cancellationToken))
                    {
                        AdvancePlay(default);
                    }
                    if (pending.GetAwaiter().GetResult() is not { } request)
                    {
                        return;
                    }
                    if (running && clock.isDue && request.command != ScriptExecutionWorldCommand.Control)
                    {
                        AdvancePlay(default);
                    }
                    if (request.command == ScriptExecutionWorldCommand.OpenPreview)
                    {
                        ReplyState(OpenPreview(new Guid(request.input.Span)));
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ClosePreview)
                    {
                        if (!previews.Remove(new Guid(request.input.Span), out var preview))
                        {
                            throw new InvalidDataException("The preview has already retired.");
                        }
                        RetirePreview(preview.session, preview.hud);
                        m_frames.AcknowledgeAsync(channel, changed: false, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.AddressPreview)
                    {
                        ServePreview(new Guid(request.input.Span));
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.RenderDocument)
                    {
                        RenderDocument(request.input, request.size);
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.RenderPreview)
                    {
                        throw new InvalidDataException("Rendering a preview requires an addressed world.");
                    }
                    if (request.command is ScriptExecutionWorldCommand.Capture or ScriptExecutionWorldCommand.CaptureRecovery)
                    {
                        ReplyCapture(
                            world,
                            interactive && rendering is not null ? requestedViewports : default,
                            request.command == ScriptExecutionWorldCommand.CaptureRecovery
                        );
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadState)
                    {
                        ReplyState(ReadWorldState(world, clockStopped: !running));
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadPage)
                    {
                        ReplyPage(world, request.input);
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadProperty)
                    {
                        ReplyProperty(world, request.input);
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.SceneEdit)
                    {
                        (ReadOnlyMemory<byte> result, bool changed) = sceneEdits.Exchange(
                            control.AdmitSceneEdit(request.input).Span,
                            running
                        );
                        m_frames.ReplyToSceneEditAsync(channel, result, changed, control, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadHierarchy)
                    {
                        long baseSequence = m_frames.DecodeHierarchySequence(request.input.Span);
                        ScriptExecutionHierarchy? current = sceneEdits.CaptureHierarchy(out string? rejection);
                        if (rejection is not null)
                        {
                            previousHierarchy = null;
                            m_frames.RejectSnapshotAsync(channel, rejection, cancellationToken).AsTask().GetAwaiter().GetResult();
                            continue;
                        }
                        if (current is not null) current = current with { modules = ReadSchedule() };
                        m_frames.ReplyHierarchyAsync(channel, current, previousHierarchy, baseSequence, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        previousHierarchy = current;
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.PickScene)
                    {
                        ScriptExecutionScenePick pick = m_frames.DecodePick(request.input.Span);
                        ScriptExecutionSceneHit? hit = rendering?.PickScene(pick);
                        m_frames.ReplyPickAsync(channel, hit, cancellationToken).AsTask().GetAwaiter().GetResult();
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadSceneInspection)
                    {
                        ScriptExecutionSceneTarget target = m_frames.DecodeSceneInspectionTarget(request.input.Span);
                        ScriptExecutionInspection? inspection = sceneEdits.CaptureInspection(target);
                        Task reply = m_frames.ReplySceneInspectionAsync(
                            channel,
                            inspection,
                            JobResourceManager.instance.RunIOAsync,
                            lifetime.Token
                        ).AsTask();
                        try
                        {
                            while (running && clock.WaitForDeadline(reply, cancellationToken))
                            {
                                AdvancePlay(default);
                            }
                            reply.GetAwaiter().GetResult();
                        }
                        catch
                        {
                            if (!reply.IsCompleted)
                            {
                                lifetime.Cancel();
                            }
                            throw;
                        }
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.RestorePreparation)
                    {
                        if (sceneSet is null || preparationJournal is null)
                        {
                            throw new InvalidDataException("An advancing script worker cannot replace its prepared scene set.");
                        }
                        sceneSet = ScriptExecutionSceneSet.ReceiveAsync(channel, preparationJournal, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult() ?? throw new EndOfStreamException("The Editor closed before refreshing the prepared scene set.");
                        if (sceneSet.randomSeed.HasValue || sceneSet.simulationState.IsEmpty)
                        {
                            throw new InvalidDataException("A preparation refresh requires a live simulation checkpoint.");
                        }
                        Restore(sceneSet);
                        _ = UpdateHierarchy();
                        requestedViewports = sceneSet.viewports;
                        AcknowledgePreparation();
                        continue;
                    }
                    if (preparationJournal is not null)
                    {
                        preparation.Dispose();
                        preparationJournal = null;
                        sceneSet = null;
                    }
                    if (request.command == ScriptExecutionWorldCommand.AuditionAudio)
                    {
                        throw new InvalidDataException("Audio audition requires an audio-only worker.");
                    }
                    if (request.command == ScriptExecutionWorldCommand.Control)
                    {
                        HandleControl(request.input);
                        continue;
                    }
                    if (running)
                    {
                        throw new InvalidDataException("Manual frames require a paused worker.");
                    }
                    input.retainHeld = false;
                    bool requestOutput = request.command == ScriptExecutionWorldCommand.AdvanceWithOutput;
                    captureSize = requestOutput ? request.size : null;
                    PrepareRendering(present: false);
                    Tick(world, input, request.input, request.deltaTime);
                    frameNumber = checked(frameNumber + 1);
                    ScriptExecutionRenderedFrame? output = requestOutput ? rendering?.Render(world, frameNumber, request.size) : null;
                    m_frames.ReplyWithOutputAsync(channel, output, input.textInput, UpdateHierarchy(), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
            }
        }
    }

    private void ServeAudition(
        RuntimeSession session,
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        AudioModule audio = session.modules.Get<AudioModule>();
        using IDisposable scope = session.EnterExecutionScope();
        using IDisposable audioScope = audio.EnterExecutionScope();
        var stateCodec = new EditorAuditionState();
        AudioVoiceHandle voice = default;
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            Task<(ScriptExecutionWorldCommand command, float deltaTime, ReadOnlyMemory<byte> input, (int width, int height) size)?>
                pending = m_frames.ReceiveAsync(channel, cancellationToken).AsTask();
            while (!pending.Wait(16, cancellationToken))
            {
                UpdateAudio();
            }
            if (pending.GetAwaiter().GetResult() is not { } request)
            {
                return;
            }
            if (request.command != ScriptExecutionWorldCommand.AuditionAudio)
            {
                throw new InvalidDataException("The audition worker cannot execute gameplay commands.");
            }
            UpdateAudio();
            var id = new Guid(request.input.Span[1..]);
            string? blocker = null;
            bool accepted = request.input.Span[0] switch
            {
                0 when id == Guid.Empty => true,
                1 when id != Guid.Empty => Play(id, out blocker),
                2 when id != Guid.Empty => ApplyMixer(id),
                3 when id == Guid.Empty => Stop(),
                _ => throw new InvalidDataException("Invalid audition operation or asset identity.")
            };
            AudioPlaybackState state = audio.TryGetVoiceState(voice, out AudioPlaybackState current)
                                       ? current
                                       : AudioPlaybackState.Invalid;
            byte[] response = stateCodec.Write(
                accepted,
                state,
                (audio.deviceState, audio.statistics, audio.CaptureMixerBusStates()),
                blocker
            );
            channel.WriteAsync(response, cancellationToken).AsTask().GetAwaiter().GetResult();
        }

        void UpdateAudio()
        {
            audio.Update((float)clock.Elapsed.TotalSeconds);
            clock.Restart();
        }

        bool ApplyMixer(Guid id)
        {
            Stop();
            return session.assets.TryLoad(id, out AudioMixerAsset? mixer)
                   && mixer is { isMissing: false } && audio.ApplyMixer(mixer);
        }

        bool Play(
            Guid id,
            out string? blocker
        ) {
            Stop();
            if (!session.assets.TryLoad(id, out AudioClipAsset? clip)
                || clip is not { isMissing: false, metadata: { } metadata }
            ) {
                blocker = "The selected clip is not in the current runtime pack.";
                return false;
            }
            blocker = audio.GetClipDecoderBlocker(metadata);
            if (blocker is not null)
            {
                return false;
            }
            if (audio.deviceState is not (AudioDeviceState.Ready or AudioDeviceState.Offline))
            {
                blocker = $"Audio output is {audio.deviceState}.";
                return false;
            }
            voice = audio.Play(clip);
            return voice.isValid;
        }

        bool Stop()
        {
            if (voice.isValid)
            {
                _ = audio.Stop(voice);
                voice = default;
            }
            return true;
        }
    }

    private string? ReadProperty(
        EngineHost host,
        RuntimeSession world,
        Guid target,
        string name
    ) {
        using IDisposable scope = world.EnterExecutionScope();
        if (name == nameof(GameScene.name) && world.scenes.Find<GameScene>(target) is { } scene)
        {
            return m_editorValueCodec.WriteJson(scene.name, typeof(string), host.serialization);
        }
        if (world.scenes.Find<EngineObject>(target) is not ISerializable value)
        {
            return null;
        }
        foreach (SerializedProperty property in host.serialization.GetProperties(value))
        {
            if (property.canRead && property.name == name)
            {
                try
                {
                    return m_editorValueCodec.WriteJson(
                        property.GetValue(),
                        property.propertyType,
                        host.serialization,
                        new WorkerAssetReferences(world, host.types)
                    );
                }
                catch (Exception failure) when (CanRejectSnapshot(failure))
                {
                    return null;
                }
            }
        }
        return null;
    }

    private PackContentStore OpenContent(
        string path,
        string fingerprint,
        EngineHost host,
        CancellationToken cancellationToken
    ) {
        var descriptor = new ContentPackDescriptor(fingerprint, Path.GetFileName(path));
        using SerializationGeneration serialization = host.serialization.CaptureGeneration();
        return m_contentPackReader.Open(File.OpenRead(path), descriptor, serialization, cancellationToken: cancellationToken);
    }

    private async Task ReplyCaptureAsync(
        RuntimeSession world,
        ScriptExecutionViewports viewports,
        FrameInputBackend? input,
        IExecutionAnimationSnapshot checkpoints,
        bool clockStopped,
        ScriptExecutionChannel destination,
        ScriptExecutionSceneJournal? journal,
        bool background,
        bool sameDeployment,
        CancellationToken cancellationToken
    ) {
        ScriptExecutionSceneSet checkpoint;
        try
        {
            // All live reads finish together before the first await. Only immutable values enter Jobs.
            RuntimeSceneSnapshot scenes = world.CaptureSceneSnapshot(
                ScriptExecutionSceneSet.SCENE_LIMIT,
                sameDeployment,
                cancellationToken
            );
            ReadOnlyMemory<byte> playback = checkpoints.Capture(world, ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT);
            if (playback.Length > ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT)
            {
                throw new InvalidDataException(
                    $"Animation state exceeds the {ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT} byte checkpoint limit."
                );
            }
            ScriptExecutionWorldState? state = ReadWorldState(world, clockStopped);
            ReadOnlyMemory<byte> simulation = world.CaptureSimulationState();
            ReadOnlyMemory<byte> held = input?.CaptureHeld() ?? default;
            IReadOnlyList<ReadOnlyMemory<byte>> payloads = background
                                                           ? await EncodeRecoveryAsync(scenes, cancellationToken).ConfigureAwait(false)
                                                           : scenes.Encode(ScriptExecutionSceneSet.SCENE_BYTES_LIMIT, cancellationToken);
            checkpoint = new ScriptExecutionSceneSet(scenes.activeSceneID, payloads)
            {
                isRecovery = sameDeployment,
                capturedState = state,
                simulationState = simulation,
                animationState = playback,
                inputState = held,
                viewports = viewports
            };
        }
        catch (Exception failure) when (CanRejectSnapshot(failure))
        {
            await m_frames.RejectSnapshotAsync(destination, $"Checkpoint capture failed. {failure.Message}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        await m_frames.ReplyToCaptureAsync(destination, checkpoint, journal, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<ReadOnlyMemory<byte>>> EncodeRecoveryAsync(
        RuntimeSceneSnapshot scenes,
        CancellationToken cancellationToken
    ) {
        // A single-quota worker needs its pool available to complete control-pipe reads during encoding.
        // The recovery barrier admits one encoding and joins its Jobs lease before publishing the payload.
        var result = new TaskCompletionSource<IReadOnlyList<ReadOnlyMemory<byte>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using DedicatedThreadLease worker = JobResourceManager.instance.StartThread("Inno.Play.Recovery", () =>
        {
            try
            {
                result.SetResult(scenes.Encode(ScriptExecutionSceneSet.SCENE_BYTES_LIMIT, cancellationToken));
            }
            catch (Exception failure)
            {
                result.SetException(failure);
            }
        });
        return await result.Task.ConfigureAwait(false);
    }

    // Project accessors can throw domain exceptions before any reply has been written.
    private static bool CanRejectSnapshot(Exception failure)
        => failure is not OutOfMemoryException
           and not StackOverflowException
           and not AccessViolationException
           and not OperationCanceledException
           && RetirementPendingException.Find(failure) is null;

    private static ScriptExecutionWorldState? ReadWorldState(
        RuntimeSession world,
        bool clockStopped = false
    ) {
        IReadOnlyList<GameScene> loaded = world.scenes.loadedScenes;
        if (loaded.Count > ScriptExecutionSceneSet.SCENE_LIMIT)
        {
            return null;
        }
        using IDisposable scope = world.EnterExecutionScope();
        var scenes = new Guid[loaded.Count];
        for (int index = 0; index < loaded.Count; index++)
        {
            scenes[index] = loaded[index].identity.persistentID;
        }
        return new ScriptExecutionWorldState(
            Time.frameCount,
            world.randomSeed,
            clockStopped || world.isPaused,
            world.scenes.activeScene?.identity.persistentID,
            scenes
        );
    }

    private sealed class FrameInputBackend : IInputBackend
    {
        private readonly EditorExecutionInput m_codec = new();
        private readonly Dictionary<int, ForwardedDevice> m_devices = [];
        private EditorExecutionInput.Frame? m_previous;
        private IInputDeviceSource? m_source;
        private bool m_restorePending;

        InputSnapshot IInputBackend.Capture(long frameIndex)
        {
            EditorExecutionInput.Frame frame = m_codec.Decode(pending, frameIndex, retainHeld ? m_previous : null);
            if (m_restorePending && m_previous is { } restored)
            {
                foreach (EditorExecutionInput.DeviceState state in restored.devices)
                {
                    InputDeviceConnection connection = m_source!.RestoreDevice(state.typeID, state.controls);
                    var device = new ForwardedDevice(state.typeID, connection);
                    foreach ((string control, double value) in state.controls)
                    {
                        device.controls.Add(control, value);
                    }
                    m_devices.Add(state.slot, device);
                }
                m_restorePending = false;
            }
            ApplyDevices(frame);
            m_previous = frame;
            return frame.input;
        }

        void IInputBackend.AttachDevices(IInputDeviceSource source) => m_source = source;

        void IInputBackend.SetTextInput(TextInputRequest? request)
            => textInput = request is null
                           ? null
                           : new ScriptExecutionTextInput(
                               request.owner.runtimeID,
                               request.area.x,
                               request.area.y,
                               request.area.width,
                               request.area.height
                           );

        void IDisposable.Dispose()
        {
            pending = default;
            m_previous = null;
            m_devices.Clear();
            m_source = null;
        }

        internal bool retainHeld { private get; set; }
        internal ScriptExecutionTextInput? textInput { get; private set; }
        internal ReadOnlyMemory<byte> pending { private get; set; }

        internal ReadOnlyMemory<byte> CaptureHeld()
            => m_previous is null ? default : m_codec.Encode(m_codec.Decode(default, 0, m_previous));

        internal void Restore(ReadOnlyMemory<byte> input)
        {
            m_previous = m_codec.Decode(input, 0);
            m_restorePending = true;
        }

        private void ApplyDevices(EditorExecutionInput.Frame frame)
        {
            foreach (EditorExecutionInput.DeviceChange change in frame.deviceChanges)
            {
                switch (change.kind)
                {
                    case InputDeviceChangeKind.Connected:
                        _ = Connect(change.slot, change.typeID);
                        break;
                    case InputDeviceChangeKind.ValueChanged:
                        SetControl(Connect(change.slot, change.typeID), change.control!, change.value);
                        break;
                    case InputDeviceChangeKind.Disconnected:
                        Disconnect(change.slot);
                        break;
                }
            }
            foreach (int slot in m_devices.Keys.ToArray())
            {
                if (!Array.Exists(frame.devices, device => device.slot == slot))
                {
                    Disconnect(slot);
                }
            }
            foreach (EditorExecutionInput.DeviceState state in frame.devices)
            {
                ForwardedDevice device = Connect(state.slot, state.typeID);
                foreach ((string control, double value) in state.controls)
                {
                    if (!device.controls.TryGetValue(control, out double current) || current != value)
                    {
                        SetControl(device, control, value);
                    }
                }
            }
        }

        private ForwardedDevice Connect(
            int slot,
            string typeID
        ) {
            if (m_devices.TryGetValue(slot, out ForwardedDevice? existing))
            {
                return existing.typeID == typeID
                       ? existing
                       : throw new InvalidDataException("An active input slot cannot change its device protocol.");
            }
            var device = new ForwardedDevice(typeID, m_source!.ConnectDevice(typeID));
            m_devices.Add(slot, device);
            return device;
        }

        private void Disconnect(int slot)
        {
            if (m_devices.Remove(slot, out ForwardedDevice? device))
            {
                device.connection.Dispose();
            }
        }

        private static void SetControl(
            ForwardedDevice device,
            string control,
            double value
        ) {
            device.connection.SetValue(control, value);
            device.controls[control] = value;
        }

        private sealed record ForwardedDevice(
            string typeID,
            InputDeviceConnection connection
        ) {
            internal Dictionary<string, double> controls { get; } = new(StringComparer.Ordinal);
        }
    }

    private sealed class EmptyAssetArtifactLookup : IAssetArtifactLookup
    {
        ArtifactLease IAssetArtifactLookup.AcquireArtifact(
            Guid persistentID,
            string outputName
        ) => throw new InvalidOperationException("This runtime session was created without a deployed asset database.");

        bool IAssetArtifactLookup.TryGetArtifact(
            Guid persistentID,
            string outputName,
            out AssetArtifactInfo? artifact
        ) {
            artifact = null;
            return false;
        }
    }
}
