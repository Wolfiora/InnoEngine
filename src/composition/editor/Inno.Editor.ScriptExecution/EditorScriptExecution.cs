using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Storage;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Content;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Audio;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Extensibility.Modules;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.Storage.Runtime;

namespace Inno.Editor.ScriptExecution;

/// <summary>
/// Composes the shipped Editor entry's headless script execution role.
/// </summary>
/// <param name="animation">
/// Optional checkpoint implementation. By default the worker uses each world's Animation subsystem.
/// </param>
public sealed class EditorScriptExecution(IExecutionAnimationSnapshot? animation = null)
{
    /// <summary>
    /// Gets the private argument that selects this role before any desktop initialization.
    /// </summary>
    public const string WORKER_ARGUMENT = ScriptExecutionWorker.ARGUMENT;

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();
    private readonly ContentPackReader m_contentPackReader = new();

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
    /// Creates the generation-owned interactive surface. Preparation and completion run on the worker thread.
    /// </param>
    /// <param name="createAudioDevice">
    /// The device factory chosen by the shipped product for worker-local audio.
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
        Func<ScriptExecutionIdentity, (int width, int height), (
            IRenderDevice device,
            IRenderLayerCompositionProgramProvider programs,
            Action<int, int> prepare,
            Func<bool> complete,
            Func<PersistentTextureHandle>? acquire,
            Action? retire
        )>? createPresentation = null,
        Func<IAudioDevice>? createAudioDevice = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(createHost);
        var worker = new ScriptExecutionWorker();
        worker.Run(productBuildID, Serve, cancellationToken);

        void Serve(
            ScriptExecutionIdentity identity,
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            using EngineHost host = createHost();
            using DiagnosticLogSink? audioDiagnostics = createAudioDevice is null
                                                        ? null
                                                        : new DiagnosticLogSink(host.diagnostics, host.logs);
            if (createAudioDevice is not null)
            {
                host.logs.RegisterSink(new ConsoleLogSink(useColors: false));
            }
            IExecutionAnimationSnapshot playback = animation ?? new ExecutionAnimationSnapshot(host.serialization);
            (string path, string fingerprint)? contentPack = worker.LoadCompilation(
                channel,
                projectDirectory,
                host.modules,
                createModuleSource,
                cancellationToken
            );
            var preparationJournal = new ScriptExecutionSceneJournal();
            var captureJournal = new ScriptExecutionSceneJournal();
            ScriptExecutionSceneSet? sceneSet = ScriptExecutionSceneSet.ReceiveAsync(channel, preparationJournal, cancellationToken)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (sceneSet is null)
            {
                return;
            }
            bool audioOnly = sceneSet.audioOnly;
            using PackContentStore? content = contentPack is { } pack
                                              ? OpenContent(pack.path, pack.fingerprint, host, cancellationToken)
                                              : null;
            byte[]? audioSettings = createAudioDevice is null ? null : ReadAudioSettings(content);
            if (audioOnly)
            {
                using RuntimeSession audition = CreateWorld(RuntimeSessionKind.Preview, new FrameInputBackend(), null);
                ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
                ServeAudition(audition, channel, cancellationToken);
                return;
            }
            var input = new FrameInputBackend();
            using RuntimeSession world = CreateWorld(RuntimeSessionKind.Play, input, sceneSet.randomSeed);
            var previews = new Dictionary<Guid, (RuntimeSession session, FrameInputBackend input)>();
            using RuntimeScenePreparation preparation = world.BeginScenePreparation();
            Restore(sceneSet);
            EditorExecutionRendering? rendering = null;
            (int width, int height)? outputSize = sceneSet.outputSize;
            var control = new ScriptExecutionControl(identity);
            var clock = new Stopwatch();
            bool running = false;
            bool interactive = false;
            long frameNumber = 0;
            (int width, int height)? presentedSize = null;
            List<(GameScene scene, ulong revision)> hierarchy = [];
            GameScene? activeScene = null;
            _ = UpdateHierarchy();
            try
            {
                AcknowledgePreparation();
                ServeFrames();
            }
            finally
            {
                rendering?.Dispose();
                foreach (var preview in previews.Values)
                {
                    preview.session.Dispose();
                }
            }

            RuntimeSession CreateWorld(
                RuntimeSessionKind kind,
                FrameInputBackend backend,
                int? seed
            ) => host.CreateSession(new RuntimeSessionOptions
            {
                kind = kind,
                contentStore = content,
                randomSeed = seed,
                discoverSubsystems = !audioOnly,
                createSubsystems = owner =>
                {
                    if (audioOnly)
                    {
                        return [CreateAudioBinding(owner)];
                    }
                    List<RuntimeSubsystemBinding> bindings =
                    [
                        RuntimeSubsystemBinding.For(owner => new InputRuntime(backend, owner.identities, owner.events)),
                        AnimationRuntime.CreateBinding()
                    ];
                    if (kind == RuntimeSessionKind.Preview)
                    {
                        bindings.Add(
                            RuntimeSubsystemBinding.For(_ => new StorageRuntime(new TransientApplicationStorage()))
                        );
                    }
                    if (createAudioDevice is not null && audioSettings is not null)
                    {
                        bindings.Add(CreateAudioBinding(owner));
                    }
                    return bindings;
                }
            });

            RuntimeSubsystemBinding CreateAudioBinding(RuntimeSession owner)
                => RuntimeSubsystemBinding.For<AudioRuntime>(context =>
                {
                    if (createAudioDevice is null || audioSettings is null)
                    {
                        throw new InvalidOperationException("The audition worker requires audio composition.");
                    }
                    EditorAudioHost audio = context.resources.Own(
                        new EditorAudioHost(
                            host.types,
                            owner.assets,
                            host.diagnostics,
                            createAudioDevice,
                            () => host.serialization.Deserialize<AudioProjectSettings>(
                                audioSettings,
                                m_assetSerializationContext.Create(owner.assets)
                            )
                        )
                    );
                    return (AudioRuntime)audio.BindRuntimeSubsystem(owner).Create(context);
                });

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
                    using IDisposable execution = candidate.EnterExecutionScope();
                    using IDisposable? audio = EnterAudioScope(candidate);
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
                        previews.Add(id, (candidate, backend));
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
                        candidate.Dispose();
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
                        ReplyCapture(preview.session, null);
                        break;
                    case ScriptExecutionWorldCommand.ReadState:
                        ReplyState(ReadWorldState(preview.session));
                        break;
                    case ScriptExecutionWorldCommand.ReadProperty:
                        ReplyProperty(preview.session, operation.input);
                        break;
                    case ScriptExecutionWorldCommand.RenderPreview:
                        ScriptExecutionRenderedFrame? image = null;
                        if (!interactive && createRendering is not null)
                        {
                            PrepareRendering(present: false, operation.size);
                            image = rendering?.RenderPreview(preview.session, id, operation.size, cancellationToken);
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
                (int width, int height)? size
            ) {
                ScriptExecutionSceneSet? checkpoint = Capture(session, size, session == world ? input : null, playback, cancellationToken);
                m_frames.ReplyToCaptureAsync(
                    channel,
                    checkpoint,
                    session == world ? captureJournal : null,
                    cancellationToken
                ).AsTask().GetAwaiter().GetResult();
            }

            void ReplyProperty(
                RuntimeSession session,
                ReadOnlyMemory<byte> request
            ) {
                (Guid target, string name) = m_frames.DecodePropertyRequest(request);
                string? json = ReadProperty(host, session, target, name);
                m_frames.ReplyToPropertyAsync(channel, json, cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            static void Tick(
                RuntimeSession session,
                FrameInputBackend backend,
                ReadOnlyMemory<byte> snapshot,
                float deltaTime
            ) {
                backend.pending = snapshot;
                try
                {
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
                if ((previewSize ?? outputSize) is not { } size)
                {
                    presentedSize = null;
                    return;
                }
                if (rendering is not null && interactive != present)
                {
                    rendering.Dispose();
                    rendering = null;
                    presentedSize = null;
                }
                interactive = present;
                if (rendering is not null)
                {
                    return;
                }
                if (present && createPresentation is not null)
                {
                    (
                        IRenderDevice device,
                        IRenderLayerCompositionProgramProvider programs,
                        Action<int, int> prepare,
                        Func<bool> complete,
                        Func<PersistentTextureHandle>? acquire,
                        Action? retire
                    ) = createPresentation(identity, size);
                    rendering = new EditorExecutionRendering(
                        identity,
                        host,
                        world,
                        content,
                        device,
                        programs,
                        size,
                        interactive: true,
                        prepare,
                        complete,
                        acquire,
                        retire
                    );
                }
                else if (!present && createRendering is not null)
                {
                    (IRenderDevice device, IRenderLayerCompositionProgramProvider programs) = createRendering();
                    rendering = new EditorExecutionRendering(identity, host, world, content, device, programs, size);
                }
            }

            void Restore(ScriptExecutionSceneSet snapshot)
            {
                using IDisposable execution = world.EnterExecutionScope();
                using IDisposable? audio = EnterAudioScope(world);
                preparation.Restore(snapshot.scenes, snapshot.activeSceneID);
                if (!snapshot.simulationState.IsEmpty)
                {
                    world.RestoreSimulationState(snapshot.simulationState.Span);
                    input.Restore(snapshot.inputState);
                    playback.Restore(world, snapshot.animationState);
                }
            }

            void AcknowledgePreparation()
            {
                presentedSize = null;
                if (outputSize is { } size)
                {
                    // Render the suspended checkpoint without ticking scripts or consuming input. A refresh
                    // can change visible data even when the paused simulation frame has not advanced.
                    PrepareRendering(present: true);
                    if (rendering is null)
                    {
                        throw new InvalidOperationException("The visible Play generation requires a presentation device.");
                    }
                    rendering.PresentCheckpoint(world, ReadFrame(), size, cancellationToken);
                    presentedSize = size;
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
                bool retainHeld = true
            ) {
                input.retainHeld = retainHeld;
                PrepareRendering(present: true);
                using (IDisposable? graphics = rendering?.EnterExecutionScope())
                {
                    Tick(world, input, snapshot, world.options.fixedDeltaTime);
                }
                if (outputSize is { } size && rendering is not null)
                {
                    // A busy presentation queue can skip a submission while the previous image
                    // still owns focus. Only acknowledge a new size after its first completed frame.
                    if (rendering.Present(world, ReadFrame(), size))
                    {
                        presentedSize = size;
                    }
                    else if (presentedSize != size)
                    {
                        presentedSize = null;
                    }
                }
            }

            void HandleControl(ReadOnlyMemory<byte> message)
            {
                (
                    ScriptExecutionOperation operation,
                    int frames,
                    ReadOnlyMemory<byte> sample,
                    (int width, int height) size
                ) = control.Admit(message);
                switch (operation)
                {
                    case ScriptExecutionOperation.Resume:
                        running = true;
                        clock.Restart();
                        break;
                    case ScriptExecutionOperation.Pause:
                        running = false;
                        clock.Reset();
                        break;
                    case ScriptExecutionOperation.Step when !running:
                        outputSize = size == default ? null : size;
                        for (int index = 0; index < frames; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AdvancePlay(index == 0 ? sample : default, retainHeld: index > 0);
                        }
                        break;
                    case ScriptExecutionOperation.Sample when running:
                        outputSize = size == default ? null : size;
                        // Consume the sample once, at the next worker deadline. The Editor never waits for it in Tick.
                        int delay = Remaining();
                        if (delay > 0 && cancellationToken.WaitHandle.WaitOne(delay))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        clock.Restart();
                        AdvancePlay(sample);
                        break;
                    default:
                        throw new InvalidDataException("The requested barrier conflicts with the Play clock.");
                }
                var receipt = new ScriptExecutionReceipt(ReadFrame(), UpdateHierarchy(), presentedSize, input.textInput);
                control.ReplyAsync(channel, receipt, cancellationToken).AsTask().GetAwaiter().GetResult();
            }

            int Remaining()
                => Math.Max(0, (int)Math.Ceiling((world.options.fixedDeltaTime - clock.Elapsed.TotalSeconds) * 1000));

            void ServeFrames()
            {
                while (true)
                {
                    Task<(
                        ScriptExecutionWorldCommand command,
                        float deltaTime,
                        ReadOnlyMemory<byte> input,
                        (int width, int height) size
                    )?> pending = m_frames.ReceiveAsync(channel, cancellationToken).AsTask();
                    while (running && !pending.IsCompleted)
                    {
                        if (pending.Wait(Remaining(), cancellationToken))
                        {
                            break;
                        }
                        clock.Restart();
                        AdvancePlay(default);
                    }
                    if (pending.GetAwaiter().GetResult() is not { } request)
                    {
                        return;
                    }
                    if (request.command == ScriptExecutionWorldCommand.AuditionAudio)
                    {
                        throw new InvalidDataException("Audio audition requires an audio-only worker.");
                    }
                    if (running && Remaining() == 0 && request.command != ScriptExecutionWorldCommand.Control)
                    {
                        clock.Restart();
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
                        preview.session.Dispose();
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
                    if (request.command == ScriptExecutionWorldCommand.RenderPreview)
                    {
                        throw new InvalidDataException("Rendering a preview requires an addressed world.");
                    }
                    if (request.command == ScriptExecutionWorldCommand.Capture)
                    {
                        ReplyCapture(world, interactive && rendering is not null ? outputSize : null);
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadState)
                    {
                        ReplyState(ReadWorldState(world));
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.ReadProperty)
                    {
                        ReplyProperty(world, request.input);
                        continue;
                    }
                    if (request.command == ScriptExecutionWorldCommand.InspectObject)
                    {
                        ReadOnlyMemory<byte>? result = InspectObject(host, world, control.AdmitInspection(request.input));
                        m_frames.ReplyToInspectionAsync(channel, result, control, cancellationToken).AsTask().GetAwaiter().GetResult();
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
                        outputSize = sceneSet.outputSize;
                        AcknowledgePreparation();
                        continue;
                    }
                    if (preparationJournal is not null)
                    {
                        preparation.Dispose();
                        preparationJournal = null;
                        sceneSet = null;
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
                    outputSize = requestOutput ? request.size : null;
                    PrepareRendering(present: false);
                    using (IDisposable? graphics = rendering?.EnterExecutionScope())
                    {
                        Tick(world, input, request.input, request.deltaTime);
                    }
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
        AudioRuntime audio = session.subsystems.GetRequiredSubsystem<AudioRuntime>();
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

    private ReadOnlyMemory<byte>? InspectObject(
        EngineHost host,
        RuntimeSession world,
        ReadOnlyMemory<byte> request
    ) {
        using IDisposable scope = world.EnterExecutionScope();
        var id = new Guid(request.Span[..16]);
        EngineObject? target = world.scenes.Find<EngineObject>(id);
        if (target is not ISerializable || target.isDestroyed)
        {
            return null;
        }
        IAssetReferenceResolver? assets = world.options.contentStore is null ? null : world.assets;
        byte[] before;
        try
        {
            before = m_scenePropertySerialization.CaptureProperties(target, host.serialization, assets);
        }
        catch (Exception failure) when (CanRejectSnapshot(failure))
        {
            return null;
        }
        if (before.Length > ScriptExecutionFrame.PROPERTY_BYTES_LIMIT)
        {
            return null;
        }
        if (request.Length == 16)
        {
            return before;
        }
        try
        {
            RestoreProperties(request.Span[16..]);
            return ReadOnlyMemory<byte>.Empty;
        }
        catch (Exception failure) when (CanRejectSnapshot(failure))
        {
            // Only acknowledge rejection after restoring the state preceding the failed setter.
            RestoreProperties(before);
            return null;
        }

        void RestoreProperties(ReadOnlySpan<byte> data)
        {
            SerializationPropertyRestoreResult result = m_scenePropertySerialization.RestoreProperties(
                target,
                data,
                host.serialization,
                assets
            );
            if (!result.success || result.ignoredCount != 0 || result.restoredCount == 0)
            {
                throw new InvalidDataException("The running object rejected the serialized property changes.");
            }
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
                    return m_editorValueCodec.WriteJson(property.GetValue(), property.propertyType, host.serialization);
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

    private static ScriptExecutionSceneSet? Capture(
        RuntimeSession world,
        (int width, int height)? outputSize,
        FrameInputBackend? input,
        IExecutionAnimationSnapshot checkpoints,
        CancellationToken cancellationToken
    ) {
        try
        {
            (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) = world.CaptureSceneSet(
                ScriptExecutionSceneSet.SCENE_LIMIT,
                ScriptExecutionSceneSet.SCENE_BYTES_LIMIT,
                cancellationToken
            );
            ReadOnlyMemory<byte> playback = checkpoints.Capture(world, ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT);
            if (playback.Length > ScriptExecutionSceneSet.ANIMATION_BYTES_LIMIT)
            {
                return null;
            }
            return new ScriptExecutionSceneSet(activeSceneID, payloads)
            {
                capturedState = ReadWorldState(world),
                simulationState = world.CaptureSimulationState(),
                animationState = playback,
                inputState = input?.CaptureHeld() ?? default,
                outputSize = outputSize
            };
        }
        catch (Exception failure) when (CanRejectSnapshot(failure))
        {
            // Reject the capture before writing any bytes. The live world still owns the next frame.
            return null;
        }
    }

    // Project accessors can throw domain exceptions before any reply has been written.
    private static bool CanRejectSnapshot(Exception failure)
        => failure is not OutOfMemoryException
           and not StackOverflowException
           and not AccessViolationException
           and not OperationCanceledException
           && RetirementPendingException.Find(failure) is null;

    private static ScriptExecutionWorldState? ReadWorldState(RuntimeSession world)
    {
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
            world.isPaused,
            world.scenes.activeScene?.identity.persistentID,
            scenes
        );
    }

    private static IDisposable? EnterAudioScope(RuntimeSession world)
        => world.subsystems.TryGetSubsystem(out AudioRuntime? audio) ? audio!.EnterExecutionScope() : null;

    private static byte[] ReadAudioSettings(PackContentStore? content)
    {
        if (content is null)
        {
            throw new InvalidDataException("The Editor audio worker requires a runtime content pack.");
        }
        using ContentReadLease document = content.Acquire(new ContentKey(AudioProjectSettings.SETTING_PROTOCOL_ID + ".inno"));
        using Stream stream = document.OpenRead();
        var bytes = new byte[checked((int)document.entry.length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private sealed class FrameInputBackend : IInputBackend
    {
        private readonly EditorExecutionInput m_codec = new();
        private InputSnapshot? m_previous;

        InputSnapshot IInputBackend.Capture(long frameIndex)
            => m_previous = m_codec.Decode(pending, frameIndex, retainHeld ? m_previous : null);

        void IInputBackend.AttachDevices(IInputDeviceSource source) {}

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

        void IDisposable.Dispose() => pending = default;

        internal bool retainHeld { private get; set; }
        internal ScriptExecutionTextInput? textInput { get; private set; }
        internal ReadOnlyMemory<byte> pending { private get; set; }

        internal ReadOnlyMemory<byte> CaptureHeld()
            => m_previous is null ? default : m_codec.Encode(m_codec.Decode(default, 0, m_previous));

        internal void Restore(ReadOnlyMemory<byte> input) => m_previous = m_codec.Decode(input, 0);
    }
}
