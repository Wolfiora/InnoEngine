using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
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
public static class EditorScriptExecution
{
    /// <summary>
    /// Gets the private argument that selects this role before any desktop initialization.
    /// </summary>
    public const string WORKER_ARGUMENT = ScriptExecutionWorker.ARGUMENT;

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
    /// <param name="createAudioDevice">
    /// The device factory chosen by the shipped product for worker-local audio.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the private worker role.
    /// </param>
    public static void Run(
        Guid productBuildID,
        string projectDirectory,
        Func<EngineHost> createHost,
        Func<ScriptExecutionModule, string, IModuleSource> createModuleSource,
        Func<(IRenderDevice device, IRenderLayerCompositionProgramProvider programs)>? createRendering = null,
        Func<IAudioDevice>? createAudioDevice = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(createHost);
        ScriptExecutionWorker.Run(productBuildID, Serve, cancellationToken);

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
            (string path, string fingerprint)? contentPack = ScriptExecutionWorker.LoadCompilation(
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
            using PackContentStore? content = contentPack is { } pack
                                              ? OpenContent(pack.path, pack.fingerprint, host, cancellationToken)
                                              : null;
            byte[]? audioSettings = createAudioDevice is null ? null : ReadAudioSettings(content);
            var input = new FrameInputBackend();
            using RuntimeSession world = CreateWorld(RuntimeSessionKind.Play, input, sceneSet.randomSeed);
            var previews = new Dictionary<Guid, (RuntimeSession session, FrameInputBackend input)>();
            using RuntimeScenePreparation preparation = world.BeginScenePreparation();
            Restore(sceneSet);
            EditorExecutionRendering? rendering = null;
            (int width, int height)? outputSize = sceneSet.outputSize;
            long frameNumber = 0;
            List<(GameScene scene, ulong revision)> hierarchy = [];
            GameScene? activeScene = null;
            _ = UpdateHierarchy();
            try
            {
                PrepareRendering();
                ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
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
                createSubsystems = owner =>
                {
                    List<RuntimeSubsystemBinding> bindings =
                    [
                        RuntimeSubsystemBinding.For(owner => new InputRuntime(backend, owner.identities, owner.events)),
                        AnimationRuntime.CreateBinding()
                    ];
                    if (kind == RuntimeSessionKind.Preview)
                    {
                        bindings.Add(RuntimeSubsystemBinding.For(_ => new StorageRuntime(new TransientApplicationStorage())));
                    }
                    if (createAudioDevice is not null && audioSettings is not null)
                    {
                        bindings.Add(
                            RuntimeSubsystemBinding.For<AudioRuntime>(context =>
                            {
                                EditorAudioHost audio = context.resources.Own(
                                    new EditorAudioHost(
                                        host.types,
                                        owner.assets,
                                        host.diagnostics,
                                        createAudioDevice,
                                        () => host.serialization.Deserialize<AudioProjectSettings>(
                                            audioSettings,
                                            AssetSerializationContext.Create(owner.assets)
                                        )
                                    )
                                );
                                return (AudioRuntime)audio.BindRuntimeSubsystem(owner).Create(context);
                            })
                        );
                    }
                    return bindings;
                }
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
                if (ScriptExecutionFrame.ReceiveAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult() is not { } operation)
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
                    case ScriptExecutionWorldCommand.Advance:
                        Tick(preview.session, preview.input, operation.input, operation.deltaTime);
                        ScriptExecutionFrame.AcknowledgeAsync(channel, changed: false, cancellationToken)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                        break;
                    default:
                        throw new InvalidDataException("The command cannot target a preview.");
                }
            }

            void ReplyState(ScriptExecutionWorldState? state)
                => ScriptExecutionFrame.ReplyToStateAsync(channel, state, cancellationToken).AsTask().GetAwaiter().GetResult();

            void ReplyCapture(
                RuntimeSession session,
                (int width, int height)? size
            ) {
                ScriptExecutionSceneSet? checkpoint = Capture(session, size, cancellationToken);
                ScriptExecutionFrame.ReplyToCaptureAsync(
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
                (Guid target, string name) = ScriptExecutionFrame.DecodePropertyRequest(request);
                string? json = ReadProperty(host, session, target, name);
                ScriptExecutionFrame.ReplyToPropertyAsync(channel, json, cancellationToken).AsTask().GetAwaiter().GetResult();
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

            void PrepareRendering()
            {
                if (rendering is null && outputSize is { } size && createRendering is not null)
                {
                    (IRenderDevice device, IRenderLayerCompositionProgramProvider programs) = createRendering();
                    rendering = new EditorExecutionRendering(identity, host, world, content, device, programs, size);
                }
            }

            void Restore(ScriptExecutionSceneSet snapshot)
            {
                using IDisposable? audio = EnterAudioScope(world);
                preparation.Restore(snapshot.scenes, snapshot.activeSceneID);
                if (!snapshot.simulationState.IsEmpty)
                {
                    world.RestoreSimulationState(snapshot.simulationState.Span);
                }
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

            void ServeFrames()
            {
                while (ScriptExecutionFrame.ReceiveAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult() is { } request)
                {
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
                        ScriptExecutionFrame.AcknowledgeAsync(channel, changed: false, cancellationToken)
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
                    if (request.command == ScriptExecutionWorldCommand.Capture)
                    {
                        ReplyCapture(world, outputSize);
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
                        ReadOnlyMemory<byte>? result = InspectObject(host, world, request.input);
                        ScriptExecutionFrame.ReplyToInspectionAsync(channel, result, cancellationToken).AsTask().GetAwaiter().GetResult();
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
                        PrepareRendering();
                        ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();
                        continue;
                    }
                    if (preparationJournal is not null)
                    {
                        preparation.Dispose();
                        preparationJournal = null;
                        sceneSet = null;
                    }
                    bool requestOutput = request.command == ScriptExecutionWorldCommand.AdvanceWithOutput;
                    outputSize = requestOutput ? request.size : null;
                    PrepareRendering();
                    using (IDisposable? graphics = rendering?.EnterExecutionScope())
                    {
                        Tick(world, input, request.input, request.deltaTime);
                    }
                    frameNumber = checked(frameNumber + 1);
                    ScriptExecutionRenderedFrame? output = requestOutput ? rendering?.Render(world, frameNumber, request.size) : null;
                    ScriptExecutionFrame.ReplyWithOutputAsync(channel, output, UpdateHierarchy(), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
            }
        }
    }

    private static ScriptExecutionSceneSet? Capture(
        RuntimeSession world,
        (int width, int height)? outputSize,
        CancellationToken cancellationToken
    ) {
        try
        {
            (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) = world.CaptureSceneSet(
                ScriptExecutionSceneSet.SCENE_LIMIT,
                ScriptExecutionSceneSet.SCENE_BYTES_LIMIT,
                cancellationToken
            );
            return new ScriptExecutionSceneSet(activeSceneID, payloads)
            {
                simulationState = world.CaptureSimulationState(),
                outputSize = outputSize
            };
        }
        catch (Exception failure) when (CanRejectSnapshot(failure))
        {
            // Reject the capture before writing any bytes. The live world still owns the next frame.
            return null;
        }
    }

    private static ReadOnlyMemory<byte>? InspectObject(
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
            before = ScenePropertySerialization.CaptureProperties(target, host.serialization, assets);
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
            SerializationPropertyRestoreResult result = ScenePropertySerialization.RestoreProperties(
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

    private static string? ReadProperty(
        EngineHost host,
        RuntimeSession world,
        Guid target,
        string name
    ) {
        using IDisposable scope = world.EnterExecutionScope();
        if (name == nameof(GameScene.name) && world.scenes.Find<GameScene>(target) is { } scene)
        {
            return EditorValueCodec.WriteJson(scene.name, typeof(string), host.serialization);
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
                    return EditorValueCodec.WriteJson(property.GetValue(), property.propertyType, host.serialization);
                }
                catch (Exception failure) when (CanRejectSnapshot(failure))
                {
                    return null;
                }
            }
        }
        return null;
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

    private static PackContentStore OpenContent(
        string path,
        string fingerprint,
        EngineHost host,
        CancellationToken cancellationToken
    ) {
        var descriptor = new ContentPackDescriptor(fingerprint, Path.GetFileName(path));
        using SerializationGeneration serialization = host.serialization.CaptureGeneration();
        return ContentPackReader.Open(File.OpenRead(path), descriptor, serialization, cancellationToken: cancellationToken);
    }

    private sealed class FrameInputBackend : IInputBackend
    {
        InputSnapshot IInputBackend.Capture(long frameIndex) => EditorExecutionInput.Decode(pending, frameIndex);

        void IInputBackend.AttachDevices(IInputDeviceSource source) {}

        void IInputBackend.SetTextInput(TextInputRequest? request)
        {
            if (request is not null)
            {
                throw new NotSupportedException("The execution worker cannot open Editor text input.");
            }
        }

        void IDisposable.Dispose() => pending = default;

        internal ReadOnlyMemory<byte> pending { private get; set; }
    }
}
