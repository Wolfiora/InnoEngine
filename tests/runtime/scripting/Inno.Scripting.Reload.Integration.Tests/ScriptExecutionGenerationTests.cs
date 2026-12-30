using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Build;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Editor.Project;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Input;
using Inno.References;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

[Collection(nameof(ScriptProcessCollection))]
public sealed class ScriptExecutionGenerationTests
{
    [Fact]
    public async Task AudioOnlyWorkerDecodesAndProcessesToneAndRejectsStaleGenerations()
    {
        string project = Directory.CreateTempSubdirectory("InnoAudioAudition").FullName;
        try
        {
            string assets = Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName;
            string fixture = Path.Combine(AppContext.BaseDirectory, "AudioFixture");
            File.Copy(Path.Combine(fixture, "Controller.cs.txt"), Path.Combine(assets, "Controller.cs"));
            File.Copy(Path.Combine(fixture, "Tone.editor.cs.txt"), Path.Combine(assets, "Tone.editor.cs"));
            File.Copy(Path.Combine(fixture, "Tone.knobpcm"), Path.Combine(assets, "Tone.knobpcm"));
            Guid build = ScriptExecutionTestHost.buildID;
            await using var execution = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--audition", project)
            );
            await using ScriptExecutionSupervisor worker = execution.CreateAuditionOwner();
            var identity = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
            (Guid mixer, Guid clip) = StageAuditionContent(project, worker, identity);
            Assert.True(worker.TryPublish(identity, null));

            var command = new byte[17];
            command[0] = 2;
            Assert.True(mixer.TryWriteBytes(command.AsSpan(1)));
            Assert.Null(await worker.ExchangeAuditionAsync(identity with { generation = 2 }, command));
            ReadOnlyMemory<byte>? reply = await worker.ExchangeAuditionAsync(identity, command);
            Assert.NotNull(reply);
            (
                bool accepted,
                _,
                (AudioDeviceState _, AudioStatistics _, IReadOnlyList<AudioMixerBusState> buses),
                _
            ) = new EditorAuditionState().Read(reply.Value);
            Assert.True(accepted);
            Assert.Contains(buses, static bus => bus.id == AudioBusID.master);

            command[0] = 1;
            Assert.True(clip.TryWriteBytes(command.AsSpan(1)));
            reply = await worker.ExchangeAuditionAsync(identity, command);
            Assert.NotNull(reply);
            Assert.True(new EditorAuditionState().Read(reply.Value).accepted);

            Array.Clear(command);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                reply = await worker.ExchangeAuditionAsync(identity, command, deadline.Token);
                Assert.NotNull(reply);
                if (new EditorAuditionState().Read(reply.Value).state == AudioPlaybackState.Completed)
                {
                    break;
                }
                await Task.Delay(15, deadline.Token);
            }
            Assert.True(File.Exists(Path.Combine(project, "processed-tone")));
            Assert.True(await worker.RetireSessionAsync(identity.sessionID));
            Assert.Null(await worker.ExchangeAuditionAsync(identity, command));
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public void PlayContentPackIncludesTargetArtifactsAndReusesUnchangedPack()
    {
        string project = Directory.CreateTempSubdirectory("InnoPlayTargetContent").FullName;
        try
        {
            using EngineHost host = ScriptExecutionTestHost.CreateHost();
            var compiler = new PlayTargetCompiler(host.generations);
            using EditorProject authoring = EditorProject.Open(
                project,
                host,
                ScriptExecutionTestHost.CreateLaunch().FileName,
                null,
                new ScriptWorkerBudget(),
                (
                    _,
                    _
                ) => compiler,
                CancellationToken.None
            );
            string first = ReadOnAssetOwnerThread(authoring, committedOnly: true);
            Assert.True(host.generations.TryEnsureReady("publish after preview staging"));
            string second = ReadOnAssetOwnerThread(authoring, committedOnly: false);
            Assert.Equal(first, second);
            Assert.Equal(1, compiler.compilations);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }

        static string ReadOnAssetOwnerThread(
            EditorProject project,
            bool committedOnly
        ) {
            Task<string> read = committedOnly
                                ? project.UseCommittedRuntimeContentPackAsync(ReadPackAsync)
                                : project.UseRuntimeContentPackAsync(ReadPackAsync);
            return read.GetAwaiter().GetResult();
        }

        static Task<string> ReadPackAsync(
            string path,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            using ZipArchive pack = ZipFile.OpenRead(path);
            ZipArchiveEntry artifact = Assert.Single(pack.Entries, entry => entry.FullName == PlayTargetCompiler.ARTIFACT);
            using var reader = new StreamReader(artifact.Open());
            Assert.Equal("compiled", reader.ReadToEnd());
            return Task.FromResult(path);
        }
    }

    [Fact]
    public void FrameInputEncodingRejectsInvalidDeviceSlotsAndOverBudgetData()
    {
        var oversizedText = new InputSnapshot(0, textInput: [new string('a', ScriptExecutionFrame.INPUT_BYTES_LIMIT)]);
        var oversizedChanges = new InputSnapshot(0, changes: new InputChange[1025]);
        InputSnapshot deviceChange = InputSnapshot.empty.WithDevices([], [default]);
        Assert.Throws<InvalidDataException>(() => new EditorExecutionInput().Encode(oversizedText));
        Assert.Throws<InvalidDataException>(() => new EditorExecutionInput().Encode(oversizedChanges));
        Assert.Throws<InvalidDataException>(() => new EditorExecutionInput().Encode(deviceChange));
    }

    [Fact]
    public async Task MalformedInputRevokesTheWorkerGeneration()
    {
        string project = Directory.CreateTempSubdirectory("InnoExecutionInput").FullName;
        string root = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
        Guid build = ScriptExecutionTestHost.buildID;
        var identity = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            ProcessOwnedDirectory directory = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration generation = await StageFilesAsync(directory, EmitProbe(), corrupt: false);
            Assert.True(await supervisor.StageAsync(identity, directory, PrepareAsync));
            Assert.True(supervisor.TryPublish(identity, expectedActive: null));

            byte[] input = new EditorExecutionInput().Encode(
                new InputSnapshot(0, keysDown: [KeyCode.A], composition: new TextComposition("©", 0, 1))
            ).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(input, 1025);
            await Assert.ThrowsAsync<InvalidDataException>(() => supervisor.AdvanceFrameAsync(identity, 0.02f, input).AsTask());
            Assert.False(supervisor.HasAuthority(identity));
            Assert.False(Directory.Exists(directory.directory));

            async Task PrepareAsync(
                ScriptExecutionChannel channel,
                CancellationToken cancellationToken
            ) {
                await generation.PrepareAsync(channel, cancellationToken);
                await new ScriptExecutionSceneSet(null, []).RestoreAsync(channel, cancellationToken);
            }
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public void APrivateWorkerLaunchAuthenticatesBeforeCreatingItsHost()
        => Assert.Throws<InvalidDataException>(() => new EditorScriptExecution().Run(
            ScriptExecutionTestHost.buildID,
            Path.GetTempPath(),
            static () => throw new InvalidOperationException("An unauthenticated launch created an engine host."),
            static (
                _,
                _
            ) => throw new InvalidOperationException("An unauthenticated launch loaded a script module."),
            cancellationToken: CancellationToken.None
        ));

    [Fact]
    public async Task CandidateRestoresAnOrderedSceneSetBeforeItCanBePublished()
    {
        string project = Directory.CreateTempSubdirectory("InnoExecutionWorld").FullName;
        string root = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
        Guid build = ScriptExecutionTestHost.buildID;
        const int SEED = -618;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        ScriptExecutionIdentity third = first with { generation = 3 };
        byte[] image = EmitProbe();
        string trace = Path.Combine(project, "frame-trace.txt");
        string error = Path.Combine(project, "worker-failure.log");
        try
        {
            (ScriptExecutionSceneSet sceneSet, byte[] content) = CaptureSceneSet(project, trace);
            File.Delete(Path.Combine(project, "Assets", "probe.txt"));
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            Assert.True(await StageAsync(first, sceneSet with { randomSeed = SEED }));
            Assert.False(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.Null(await supervisor.CaptureCheckpointAsync(first));
            Assert.False(File.Exists(trace));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            Assert.NotNull(await supervisor.CaptureCheckpointAsync(first));
            Assert.False(File.Exists(trace));
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.Equal("Awake:worker text:0|Update|Update", await File.ReadAllTextAsync(trace));
            ScriptExecutionCheckpoint checkpoint = Assert.IsType<ScriptExecutionCheckpoint>(await supervisor.CaptureCheckpointAsync(first));
            Assert.Equal(first, checkpoint.identity);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => StageAsync(second, sceneSet with { activeSceneID = Guid.NewGuid() })
            );
            Assert.False(supervisor.TryPublish(second, first));
            Assert.True(supervisor.HasAuthority(first));
            await Assert.ThrowsAsync<InvalidDataException>(() => StageAsync(second, sceneSet, corruptPack: true));
            Assert.True(supervisor.HasAuthority(first));
            // This worker has no presentation device. It must reject a visible checkpoint before publication.
            await Assert.ThrowsAsync<InvalidDataException>(
                () => StageAsync(second, sceneSet with { viewports = new ScriptExecutionViewports((640, 360), null) })
            );
            Assert.False(supervisor.TryPublish(second, first));
            Assert.True(supervisor.HasAuthority(first));
            Assert.Equal("Awake:worker text:0|Update|Update", await File.ReadAllTextAsync(trace));
            Assert.True(await StageAsync(second, sceneSet));
            Assert.False(supervisor.TryPublish(second, first));
            Assert.True(supervisor.HasAuthority(first));
            Assert.True(await supervisor.RetireInactiveAsync());
            Assert.True(await StageAsync(third, sceneSet, checkpoint: checkpoint));
            ReadOnlyMemory<byte> pressed = new EditorExecutionInput().Encode(
                new InputSnapshot(2, keysDown: [KeyCode.A], keysPressed: [KeyCode.A])
            );
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f, pressed));
            ScriptExecutionWorldState changed = Assert.IsType<ScriptExecutionWorldState>(await supervisor.ReadWorldStateAsync(first));
            Assert.Equal(3, changed.frameCount);
            Assert.Equal(sceneSet.activeSceneID, changed.sceneIDs[0]);
            Assert.Equal(sceneSet.activeSceneID, changed.activeSceneID);
            Assert.False(supervisor.TryPublish(third, first));
            Assert.True(supervisor.HasAuthority(first));
            checkpoint = Assert.IsType<ScriptExecutionCheckpoint>(await supervisor.CaptureCheckpointAsync(first));
            Assert.True(await supervisor.RefreshHandoffAsync(third, checkpoint));
            Assert.Equal("Awake:worker text:0|Update|Update|Update", await File.ReadAllTextAsync(trace));
            Assert.True(supervisor.TryPublish(third, first));
            Assert.False(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.Null(await supervisor.CaptureCheckpointAsync(first));
            ScriptExecutionWorldState restored = Assert.IsType<ScriptExecutionWorldState>(await supervisor.ReadWorldStateAsync(third));
            Assert.Equal(changed.sceneIDs, restored.sceneIDs);
            Assert.Equal(changed.activeSceneID, restored.activeSceneID);
            Assert.Equal(changed.frameCount, restored.frameCount);
            Assert.True(await supervisor.AdvanceFrameAsync(third, 0.009f));
            Assert.Equal(new[] { "1:False", "2:False", "3:True", "4:False" }, File.ReadAllLines(trace + ".input"));
            Assert.Equal("4", File.ReadAllText(trace + ".fixed"));
            Assert.Equal("3,4,", File.ReadAllText(trace + ".voices"));
            Assert.Equal("Awake:worker text:3|Update", await File.ReadAllTextAsync(trace));
            string[] simulation = await File.ReadAllLinesAsync(trace + ".simulation");
            Assert.Equal(5, simulation.Length);
            Assert.Equal(SEED, int.Parse(simulation[0], System.Globalization.CultureInfo.InvariantCulture));
            var expectedStream = new RandomStream(SEED);
            for (int frame = 1; frame <= 4; frame++)
            {
                Assert.Equal($"{frame}:{expectedStream.NextInt32(0, int.MaxValue)}", simulation[frame]);
            }
            Assert.True(await supervisor.RetireInactiveAsync());

            async Task<bool> StageAsync(
                ScriptExecutionIdentity identity,
                ScriptExecutionSceneSet state,
                bool corruptPack = false,
                ScriptExecutionCheckpoint? checkpoint = null
            ) {
                ProcessOwnedDirectory directory = await ProcessOwnedDirectory.CreateAsync(root);
                ScriptExecutionGeneration generation = await StageFilesAsync(directory, image, corrupt: false);
                string fingerprint = Convert.ToHexString(SHA256.HashData(content));
                string packName = $"content-{fingerprint}.pack";
                byte[] pack = (byte[])content.Clone();
                if (corruptPack)
                {
                    pack[^1] ^= 1;
                }
                await File.WriteAllBytesAsync(Path.Combine(directory.directory, packName), pack);
                generation = generation with
                {
                    artifacts = new Dictionary<string, string>(generation.artifacts) { [packName] = fingerprint },
                    contentPack = packName
                };
                if (checkpoint is not null)
                {
                    return await supervisor.StageHandoffAsync(identity, directory, generation.PrepareAsync, checkpoint);
                }
                try
                {
                    return await supervisor.StageAsync(
                        identity,
                        directory,
                        async (
                            channel,
                            cancellationToken
                        ) =>
                        {
                            await generation.PrepareAsync(channel, cancellationToken);
                            await state.RestoreAsync(channel, cancellationToken);
                        }
                    );
                }
                catch (InvalidDataException)
                {
                    Assert.False(Directory.Exists(directory.directory));
                    throw;
                }
            }
        }
        catch (InvalidDataException failure) when (File.Exists(error))
        {
            throw new InvalidDataException(await File.ReadAllTextAsync(error), failure);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public async Task WorkerLoadsTheVerifiedModuleAndRejectsAnAlteredReplacement()
    {
        string project = Directory.CreateTempSubdirectory("InnoExecution").FullName;
        string root = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        byte[] image = EmitProbe();
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            ProcessOwnedDirectory valid = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration accepted = await StageFilesAsync(valid, image, corrupt: false);
            Assert.True(await supervisor.StageAsync(first, valid, PrepareEmptyWorldAsync));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f));

            ProcessOwnedDirectory damaged = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration rejected = await StageFilesAsync(damaged, image, corrupt: true);
            await Assert.ThrowsAsync<InvalidDataException>(() => supervisor.StageAsync(second, damaged, rejected.PrepareAsync).AsTask());
            Assert.False(supervisor.TryPublish(second, first));
            Assert.True(supervisor.HasAuthority(first));
            Assert.True(Directory.Exists(valid.directory));
            Assert.False(Directory.Exists(damaged.directory));

            ProcessOwnedDirectory expanded = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration undeclared = await StageFilesAsync(expanded, image, corrupt: false);
            await File.WriteAllBytesAsync(Path.Combine(expanded.directory, "Inno.Execution.Probe.deps.json"), []);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => supervisor.StageAsync(second, expanded, undeclared.PrepareAsync).AsTask()
            );
            Assert.True(supervisor.HasAuthority(first));
            Assert.False(Directory.Exists(expanded.directory));

            async Task PrepareEmptyWorldAsync(
                ScriptExecutionChannel channel,
                CancellationToken cancellationToken
            ) {
                await accepted.PrepareAsync(channel, cancellationToken);
                await new ScriptExecutionSceneSet(null, []).RestoreAsync(channel, cancellationToken);
            }
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public async Task AnAbsentScriptRetainsItsSerializedStateUntilAWorkerCanLoadItAgain()
    {
        string project = Directory.CreateTempSubdirectory("InnoExecutionMissing").FullName;
        string trace = Path.Combine(project, "restored.txt");
        Guid build = ScriptExecutionTestHost.buildID;
        var missing = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity recovered = missing with { generation = 2 };
        try
        {
            ScriptExecutionSceneSet authored = CreateAuthoredScene();
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            string root = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
            ProcessOwnedDirectory missingFiles = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration missingGeneration = await StageFilesAsync(missingFiles, EmitProbe(), corrupt: false);
            Assert.True(await supervisor.StageAsync(missing, missingFiles, PrepareMissingAsync));
            Assert.True(supervisor.TryPublish(missing, expectedActive: null));
            Assert.True(await supervisor.AdvanceFrameAsync(missing, 0.02f));
            Assert.False(File.Exists(trace));

            ScriptExecutionCheckpoint checkpoint = Assert.IsType<ScriptExecutionCheckpoint>(
                await supervisor.CaptureCheckpointAsync(missing)
            );
            ProcessOwnedDirectory recoveredFiles = await ProcessOwnedDirectory.CreateAsync(root);
            ScriptExecutionGeneration recoveredGeneration = await StageFilesAsync(
                recoveredFiles,
                EmitMissingProbe(trace, initialValue: 990),
                corrupt: false
            );
            Assert.True(await supervisor.StageHandoffAsync(recovered, recoveredFiles, recoveredGeneration.PrepareAsync, checkpoint));
            Assert.False(File.Exists(trace));
            Assert.True(supervisor.TryPublish(recovered, missing));
            Assert.True(await supervisor.AdvanceFrameAsync(recovered, 0.02f));
            Assert.Equal("42", await File.ReadAllTextAsync(trace));
            Assert.True(await supervisor.RetireInactiveAsync());

            async Task PrepareMissingAsync(
                ScriptExecutionChannel channel,
                CancellationToken cancellationToken
            ) {
                await missingGeneration.PrepareAsync(channel, cancellationToken);
                await authored.RestoreAsync(channel, cancellationToken);
            }
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }

        ScriptExecutionSceneSet CreateAuthoredScene()
        {
            string modulePath = Path.Combine(project, "Inno.Execution.Probe.dll");
            File.WriteAllBytes(modulePath, EmitMissingProbe(trace, initialValue: 42));
            using EngineHost source = ScriptExecutionTestHost.CreateHost();
            _ = source.modules.Load(new DotNetModuleSource
            {
                artifactRootDirectory = Path.Combine(project, "AuthoringModules"),
                moduleName = "Plugin.Probe",
                mainAssemblyPath = modulePath
            });
            return SerializeAuthoredScene(source, out _);
        }
    }

    [Fact]
    public async Task ACompiledReplacementRunsNewCodeWithTheLiveComponentState()
    {
        string project = Directory.CreateTempSubdirectory("InnoCompiledHandoff").FullName;
        string trace = Path.Combine(project, "compiled-trace.txt");
        string error = Path.Combine(project, "worker-failure.log");
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            Assert.True(CompileAndStage(first, increment: 1, checkpoint: null));
            Assert.Null(await supervisor.ReadWorldStateAsync(first));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            ScriptExecutionWorldState initial = Assert.IsType<ScriptExecutionWorldState>(await supervisor.ReadWorldStateAsync(first));
            Assert.Equal(0, initial.frameCount);
            Assert.True(initial.isPaused);
            Assert.Equal(Assert.Single(initial.sceneIDs), initial.activeSceneID);
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.Equal("1", File.ReadAllText(trace));
            ScriptExecutionCheckpoint checkpoint = Assert.IsType<ScriptExecutionCheckpoint>(
                await supervisor.CaptureCheckpointAsync(first)
            );
            Assert.True(CompileAndStage(second, increment: 10, checkpoint));
            Assert.Equal("1", File.ReadAllText(trace));
            Assert.True(supervisor.TryPublish(second, first));
            Assert.Null(await supervisor.ReadWorldStateAsync(first));
            ScriptExecutionWorldState resumed = Assert.IsType<ScriptExecutionWorldState>(await supervisor.ReadWorldStateAsync(second));
            Assert.Equal(1, resumed.frameCount);
            Assert.Equal(initial.randomSeed, resumed.randomSeed);
            Assert.Equal(initial.sceneIDs, resumed.sceneIDs);
            Assert.Equal(initial.activeSceneID, resumed.activeSceneID);
            ReadOnlyMemory<byte> frameInput = new EditorExecutionInput().Encode(
                new InputSnapshot(
                    0,
                    keysDown: [KeyCode.A],
                    keysPressed: [KeyCode.A],
                    mouseDelta: new Vector2(2, -3),
                    textInput: ["字"],
                    changes: [new InputChange(InputChangeKind.KeyPressed, key: KeyCode.A)],
                    composition: new TextComposition("文", 0, 1)
                )
            );
            Assert.False(await supervisor.AdvanceFrameAsync(first, 0.02f, frameInput));
            Assert.True(await supervisor.AdvanceFrameAsync(second, 0.02f, frameInput));
            Assert.Equal("11", File.ReadAllText(trace));
            Assert.Equal("True:True:2:-3:字:KeyPressed:文", File.ReadAllText(trace + ".input"));
            Assert.True(await supervisor.AdvanceFrameAsync(second, 0.02f));
            Assert.Equal("21", File.ReadAllText(trace));
            Assert.Equal("True", File.ReadAllText(trace + ".animation"));
            Assert.Equal("False:False:0:0:::", File.ReadAllText(trace + ".input"));
            ScriptExecutionWorldState advanced = Assert.IsType<ScriptExecutionWorldState>(await supervisor.ReadWorldStateAsync(second));
            Assert.Equal(3, advanced.frameCount);
            Assert.True(await supervisor.RetireInactiveAsync());

            bool CompileAndStage(
                ScriptExecutionIdentity identity,
                int increment,
                ScriptExecutionCheckpoint? checkpoint
            ) {
                using EngineHost source = ScriptExecutionTestHost.CreateHost();
                using EditorProject authoring = EditorProject.Open(project, source, ScriptExecutionTestHost.CreateLaunch().FileName);
                string script = Path.Combine(project, "Assets", "CheckpointBehavior.cs");
                string path = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(trace, quote: true);
                File.WriteAllText(script, $$"""
                    using InnoEngine.Animation;
                    using InnoEngine.Input;
                    using InnoEngine.Reflection;
                    using InnoEngine.Scene;
                    using InnoEngine.Serialization;

                    [StableTypeID("bb636cb1-0401-43ec-8772-a8b86948667e")]
                    public sealed class CheckpointBehavior : GameBehavior
                    {
                        private AnimationPlaybackHandle m_playback;

                        [SerializableProperty]
                        public int count { get; set; }

                        protected override void Awake()
                            => m_playback = Animation.Play(new AnimationClipAsset { duration = 1 }, AnimationTarget.samplingOnly);

                        protected override void Update()
                        {
                            if (!Animation.TryGetState(m_playback, out _, out float elapsed))
                            {
                                throw new System.InvalidOperationException("The worker did not retain its local animation playback.");
                            }
                            System.IO.File.WriteAllText({{path}} + ".animation", (elapsed > 0).ToString());
                            var input = Input.snapshot;
                            var text = input.textInput.Count == 0 ? "" : input.textInput[0];
                            var change = input.changes.Count == 0 ? "" : input.changes[0].kind.ToString();
                            System.IO.File.WriteAllText(
                                {{path}} + ".input",
                                $"{input.IsKeyDown(KeyCode.A)}:{input.WasKeyPressed(KeyCode.A)}:"
                                    + $"{input.mouseDelta.x}:{input.mouseDelta.y}:{text}:{change}:{input.composition?.text}"
                            );
                            count += {{increment}};
                            System.IO.File.WriteAllText({{path}}, count.ToString());
                        }
                    }
                    """);
                authoring.assets.Rescan();
                ScriptCompilationResult compilation = authoring.compiler.CompileAuthoringGenerationAsync().GetAwaiter().GetResult();
                Assert.True(compilation.success, string.Join(Environment.NewLine, compilation.diagnostics));
                if (checkpoint is null)
                {
                    ScriptExecutionSceneSet sceneSet = CreateCompiledScene(compilation, source, out _);
                    return authoring.UseRuntimeContentPackAsync((
                        pack,
                        cancellationToken
                    ) => supervisor.StageCompilationAsync(
                        identity,
                        project,
                        compilation,
                        sceneSet,
                        pack,
                        cancellationToken
                    ).AsTask()).GetAwaiter().GetResult();
                }
                return authoring.UseRuntimeContentPackAsync((
                    pack,
                    cancellationToken
                ) => supervisor.StageCompilationHandoffAsync(
                    identity,
                    project,
                    compilation,
                    checkpoint,
                    pack,
                    cancellationToken
                ).AsTask()).GetAwaiter().GetResult();
            }
        }
        catch (InvalidDataException failure) when (File.Exists(error))
        {
            throw new InvalidDataException(await File.ReadAllTextAsync(error), failure);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public async Task PausedEditAfterCandidatePreparationRefreshesTheHandoffWithoutTicking()
    {
        string project = Directory.CreateTempSubdirectory("InnoPausedHandoff").FullName;
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(
                ScriptExecutionTestHost.buildID,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            await VerifyHandoffAsync(supervisor);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }

        Task VerifyHandoffAsync(ScriptExecutionSupervisor supervisor)
        {
            using EngineHost source = ScriptExecutionTestHost.CreateHost();
            using EditorProject authoring = EditorProject.Open(project, source, ScriptExecutionTestHost.CreateLaunch().FileName);
            using var world = new ScriptExecutionSession(authoring, supervisor);
            ScriptExecutionPublicationResult beforePreparation = world.AdvancePublication();
            Assert.Equal(ScriptExecutionPublication.Failed, beforePreparation.state);
            Assert.Equal(ScriptExecutionFailure.NoActiveGeneration, beforePreparation.reason);
            Assert.Null(beforePreparation.identity);
            string attempts = Path.Combine(project, "interrupted-edit.txt");
            ScriptCompilationResult initial = Compile(1);
            ScriptExecutionSceneSet sceneSet = CreateCompiledScene(initial, source, out Guid probe);
            world.Prepare(initial, sceneSet);
            Assert.True(SpinWaitForPublication());
            ScriptExecutionPublicationResult published = world.AdvancePublication();
            Assert.Equal(ScriptExecutionPublication.Published, published.state);
            Assert.Equal(world.active, published.identity);
            Assert.Equal(ScriptExecutionFailure.None, published.reason);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            world.Pause();
            using var inputIdentities = new IdentityAllocator();
            var pad = new InputDeviceState(
                new RuntimeIdentity(inputIdentities.domainID, 1),
                Gamepad.TYPE_ID,
                new Dictionary<string, double> { [nameof(GamepadControl.South)] = 1 }
            );
            var pressed = new InputSnapshot(0, keysDown: [KeyCode.A], keysPressed: [KeyCode.A]);
            world.Step(1, new EditorExecutionInput().Encode(pressed.WithDevices([pad], [])), default);
            Assert.Equal("true", world.ReadProperty(probe, "gamepadSouthDown"));
            Assert.Equal("1", world.ReadProperty(probe, "gamepadPresses"));
            Assert.Equal("1", world.ReadProperty(probe, "keyPresses"));
            ScriptExecutionIdentity first = Assert.IsType<ScriptExecutionIdentity>(world.active);
            ScriptExecutionHierarchy before = Assert.IsType<ScriptExecutionHierarchy>(
                world.ReadHierarchyAsync(first, timeout.Token).GetAwaiter().GetResult()
            );
            world.PumpHierarchy();
            ScriptExecutionHierarchyObject target = Assert.Single(Assert.Single(before.scenes).objects);
            long frame = world.ReadState().frameCount;
            ulong editVersion = world.sceneEditVersion;
            string deployments = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
            string activeDeployment = Assert.Single(Directory.EnumerateDirectories(deployments));

            world.Prepare(Compile(2, rejectCheckpoint: true));
            InvalidDataException failure = Assert.Throws<InvalidDataException>(() => SpinWaitForPublication());
            Assert.Equal("The script execution worker did not restore the scene set.", failure.Message);
            string diagnostics = File.ReadAllText(Path.Combine(project, "worker-failure.log"));
            Match rejectedCandidate = Regex.Match(diagnostics, @"Cannot restore the checkpoint\. Worker PID: ([0-9]+)\.");
            Assert.True(int.TryParse(rejectedCandidate.Groups[1].Value, out int failedPID), diagnostics);
            Assert.False(ScriptExecutionTestHost.IsRunning(failedPID));
            Assert.Equal(first, world.active);
            ScriptExecutionWorldState retained = world.ReadState();
            Assert.True(retained.isPaused);
            Assert.Equal(frame, retained.frameCount);
            Assert.Equal("1", world.ReadProperty(probe, "gamepadPresses"));
            Assert.Equal(activeDeployment, Assert.Single(Directory.EnumerateDirectories(deployments)));
            Assert.True(world.canSubmitSceneEdit);

            world.Prepare(Compile(3, exceedBudget: true));
            InvalidDataException projection = Assert.Throws<InvalidDataException>(() => SpinWaitForPublication());
            Assert.Contains("hierarchy exceeds the 16777216 byte transfer limit", projection.Message, StringComparison.Ordinal);
            Assert.Equal(first, world.active);
            Assert.Equal(frame, world.ReadState().frameCount);
            Assert.True(world.canSubmitSceneEdit);
            Assert.Equal(activeDeployment, Assert.Single(Directory.EnumerateDirectories(deployments)));

            world.Prepare(Compile(4));
            world.WaitForPreparation(CancellationToken.None);
            using var handoff = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.True(world.canSubmitSceneEdit);
            var edit = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(1),
                1,
                ScriptExecutionSceneEditOperation.SetMetadata,
                [],
                [],
                metadata: [new ScriptExecutionSceneMetadataEdit(
                    target.target,
                    new ScriptExecutionSceneMetadataChange(null, null, null, null, target.name, "Edited after checkpoint")
                )]
            );
            Task<ScriptExecutionSceneEditReceipt> admitted = world.ExchangeSceneEditAsync(first, edit, handoff.Token).AsTask();
            Assert.Equal(ScriptExecutionPublication.Preparing, world.AdvancePublication().state);
            Assert.Equal(first, world.active);
            Assert.False(world.canSubmitSceneEdit);
            Assert.Equal(ScriptExecutionSceneEditState.Applied, admitted.GetAwaiter().GetResult().state);
            ScriptExecutionSceneEdit late = edit with { requestID = ScriptExecutionSceneEdit.CreateRequestID(2), sequence = 2 };
            Assert.Equal(
                ScriptExecutionSceneEditState.Rejected,
                world.ExchangeSceneEditAsync(first, late, handoff.Token).GetAwaiter().GetResult().state
            );
            Assert.True(SpinWaitForPublication());

            ScriptExecutionIdentity second = Assert.IsType<ScriptExecutionIdentity>(world.active);
            Assert.True(second.generation > first.generation);
            Assert.Equal(editVersion + 1, world.sceneEditVersion);
            Assert.True(world.canSubmitSceneEdit);
            ScriptExecutionHierarchy inherited = Assert.IsType<ScriptExecutionHierarchy>(world.hierarchy);
            Assert.Equal(second, inherited.identity);
            ScriptExecutionWorldState state = world.ReadState();
            Assert.True(state.isPaused);
            Assert.Equal(frame, state.frameCount);
            ScriptExecutionHierarchyObject renamed = Assert.Single(Assert.Single(inherited.scenes).objects);
            Assert.Equal(target.target.persistentID, renamed.target.persistentID);
            Assert.Equal("Edited after checkpoint", renamed.name);
            Assert.Equal(
                ScriptExecutionSceneEditState.TargetUnavailable,
                world.ExchangeSceneEditAsync(first, edit, handoff.Token).GetAwaiter().GetResult().state
            );

            world.Resume();
            Assert.True(SpinWait.SpinUntil(() => world.ReadState().frameCount > frame, TimeSpan.FromSeconds(5)));
            world.Pause();
            Assert.Equal("true", world.ReadProperty(probe, "gamepadSouthDown"));
            Assert.Equal("1", world.ReadProperty(probe, "gamepadPresses"));
            Assert.Equal("1", world.ReadProperty(probe, "keyPresses"));
            var codec = new EditorExecutionInput();
            world.Step(1, codec.Encode(InputSnapshot.empty), default);
            Assert.Equal("false", world.ReadProperty(probe, "gamepadSouthDown"));
            var reconnected = new InputDeviceState(
                new RuntimeIdentity(inputIdentities.domainID, 2),
                Gamepad.TYPE_ID,
                pad.controls
            );
            world.Step(1, codec.Encode(InputSnapshot.empty.WithDevices([reconnected], [])), default);
            Assert.Equal("true", world.ReadProperty(probe, "gamepadSouthDown"));
            Assert.Equal("2", world.ReadProperty(probe, "gamepadPresses"));
            world.retirement.GetAwaiter().GetResult();

            long stepped = world.acknowledgedFrame;
            Assert.True(supervisor.RetireSessionAsync(second.sessionID).AsTask().GetAwaiter().GetResult());
            Assert.True(world.RecoverIfFailed());
            Assert.Equal(stepped, world.acknowledgedFrame);
            Assert.Equal("2", world.ReadProperty(probe, "gamepadPresses"));
            ScriptExecutionIdentity running = Assert.IsType<ScriptExecutionIdentity>(world.active);

            // Recover from a running sample without a Pause or Step replacing its checkpoint.
            world.Resume();
            ReadOnlyMemory<byte> empty = codec.Encode(InputSnapshot.empty);
            Assert.True(SpinWait.SpinUntil(ReachCheckpoint, TimeSpan.FromSeconds(10)));

            bool ReachCheckpoint()
            {
                if (!world.Poll()) return false;
                if (world.acknowledgedFrame - stepped >= 120) return true;
                world.Sample(empty, default);
                return false;
            }

            long boundary = world.acknowledgedFrame;
            world.Sample(empty, default);
            Assert.True(SpinWait.SpinUntil(world.Poll, TimeSpan.FromSeconds(5)));
            long captured = world.acknowledgedFrame;
            Assert.True(captured > boundary);
            world.Sample(empty, default);
            Assert.True(SpinWait.SpinUntil(world.Poll, TimeSpan.FromSeconds(5)));
            Assert.True(world.acknowledgedFrame > captured);
            bool Received() => world.ReadHierarchyAsync(running).GetAwaiter().GetResult() is not null;

            Assert.True(SpinWait.SpinUntil(Received, TimeSpan.FromSeconds(5)));
            Assert.True(supervisor.RetireSessionAsync(running.sessionID).AsTask().GetAwaiter().GetResult());
            Assert.True(world.RecoverIfFailed());
            Assert.Equal(captured, world.acknowledgedFrame);
            ScriptExecutionIdentity recovered = Assert.IsType<ScriptExecutionIdentity>(world.active);
            Assert.True(recovered.generation > running.generation);
            Assert.False(world.PreservesCheckpoint(second.sessionID, second.generation));
            ScriptExecutionHierarchy restored = Assert.IsType<ScriptExecutionHierarchy>(world.hierarchy);
            Assert.Equal(recovered, restored.identity);
            ScriptExecutionHierarchyObject restoredObject = Assert.Single(Assert.Single(restored.scenes).objects);
            Assert.Equal("Edited after checkpoint", restoredObject.name);
            Assert.True(world.ReadState().isPaused);

            ScriptExecutionSceneTarget component = restoredObject.components.Single(item => item.target.persistentID == probe).target;
            ScriptExecutionInspection inspection = Assert.IsType<ScriptExecutionInspection>(
                world.ReadSceneInspection(recovered, component)
            );
            ScriptExecutionProperty presses = inspection.properties.Single(item => item.name == "gamepadPresses");
            var interrupted = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(1),
                1,
                ScriptExecutionSceneEditOperation.SetProperties,
                [],
                [],
                properties: [new ScriptExecutionScenePropertyEdit(
                    component,
                    new ScriptExecutionPropertyChange(presses.name, presses.contracts[0].contract, presses.json!, "-1")
                )]
            );
            using var delivery = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            ScriptExecutionSceneEditReceipt unknown = world.ExchangeSceneEditAsync(recovered, interrupted, delivery.Token)
                .GetAwaiter()
                .GetResult();
            Assert.Equal(interrupted.requestID, unknown.requestID);
            Assert.Equal(ScriptExecutionSceneEditState.OutcomeUnknown, unknown.state);
            Assert.False(supervisor.HasAuthority(recovered));
            var lookup = new ScriptExecutionSceneEdit(interrupted.requestID, 0, ScriptExecutionSceneEditOperation.Lookup, [], []);
            Assert.Equal(
                ScriptExecutionSceneEditState.OutcomeUnknown,
                world.ExchangeSceneEditAsync(recovered, lookup, delivery.Token).GetAwaiter().GetResult().state
            );
            Assert.Equal("x", File.ReadAllText(attempts));
            InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => world.RecoverIfFailed());
            Assert.Equal("No committed checkpoint is available.", missing.Message);
            return world.retirement;

            bool SpinWaitForPublication()
                => SpinWait.SpinUntil(() => world.AdvancePublication().IsPublished(), TimeSpan.FromSeconds(30));

            ScriptCompilationResult Compile(
                int revision,
                bool rejectCheckpoint = false,
                bool exceedBudget = false
            ) {
                string attemptPath = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(attempts, quote: true);
                string oversizedName = exceedBudget ? "gameObject.name = new string('x', 17 * 1024 * 1024);" : string.Empty;
                string restoreGuard = rejectCheckpoint
                    ? """
                        if (value == 1)
                            throw new System.InvalidOperationException($"Cannot restore the checkpoint. Worker PID: {System.Environment.ProcessId}.");
                        """
                    : string.Empty;
                File.WriteAllText(Path.Combine(project, "Assets", "CheckpointBehavior.cs"), $$"""
                    using System.Linq;
                    using InnoEditor.Annotations;
                    using InnoEngine.Input;
                    using InnoEngine.Reflection;
                    using InnoEngine.Scene;
                    using InnoEngine.Serialization;

                    [StableTypeID("bb636cb1-0401-43ec-8772-a8b86948667e")]
                    public sealed class CheckpointBehavior : GameBehavior
                    {
                        [SerializableProperty]
                        public bool gamepadSouthDown { get; set; }

                        [SerializableProperty, PlayEditable]
                        public int gamepadPresses
                        {
                            get => field;
                            set
                            {
                                {{restoreGuard}}
                                {{oversizedName}}
                                field = value;
                                if (value == -1 && System.Environment.ProcessId != {{Environment.ProcessId}})
                                {
                                    System.IO.File.AppendAllText({{attemptPath}}, "x");
                                    System.Environment.Exit(1);
                                }
                            }
                        }

                        [SerializableProperty]
                        public int keyPresses { get; set; }

                        public int revision => {{revision}};

                        protected override void Update()
                        {
                            gamepadSouthDown = Input.snapshot.devices.Any(device =>
                                device.typeID == Gamepad.TYPE_ID
                                && device.controls.TryGetValue(nameof(GamepadControl.South), out double value)
                                && value == 1);
                            gamepadPresses += Input.snapshot.deviceChanges.Count(change =>
                                change.typeID == Gamepad.TYPE_ID
                                && change.kind == InputDeviceChangeKind.ValueChanged
                                && change.controlID == nameof(GamepadControl.South)
                                && change.value == 1);
                            if (Input.snapshot.WasKeyPressed(KeyCode.A))
                            {
                                keyPresses++;
                            }
                        }
                    }
                    """);
                authoring.assets.Rescan();
                ScriptCompilationResult compilation = authoring.compiler.CompileAuthoringGenerationAsync().GetAwaiter().GetResult();
                Assert.True(compilation.success, string.Join(Environment.NewLine, compilation.diagnostics));
                return compilation;
            }
        }
    }

    private static (Guid mixer, Guid clip) StageAuditionContent(
        string project,
        ScriptExecutionSupervisor worker,
        ScriptExecutionIdentity identity
    ) {
        using EngineHost engine = ScriptExecutionTestHost.CreateHost();
        using EditorProject authoring = EditorProject.Open(project, engine, ScriptExecutionTestHost.CreateLaunch().FileName);
        AssetPath path = AssetPath.Project("Audition.iasset");
        Assert.True(authoring.assets.Save(path, new AudioMixerAsset { mixerTypeId = "fixture.mixer" }));
        Assert.True(authoring.assets.TryGetInfo(path, out AssetInfo? info));
        using var endpoint = new ScriptAuthoringSession(project, typeof(ScriptExecutionTestHost).Assembly.Location);
        using var reload = new ScriptReloadHost(
            new ScriptReloadOptions(),
            authoring.compiler,
            authoring.assets,
            authoring.plugins,
            engine.modules,
            new AuditionAuthoring(),
            engine.diagnostics,
            endpoint
        );
        reload.Start();
        Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? compiling));
        ScriptCompilationResult compilation = compiling!.GetAwaiter().GetResult();
        Assert.True(compilation.success, string.Join(Environment.NewLine, compilation.diagnostics));
        Assert.True(reload.ApplyPendingReload());
        authoring.assets.Rescan();
        authoring.assets.WaitForIdle();
        Assert.True(authoring.assets.TryGetInfo(AssetPath.Project("Tone.knobpcm"), out AssetInfo? tone));
        Assert.Equal(AssetImportStatus.Imported, tone!.status);
        var start = new ScriptExecutionSceneSet(null, []) { audioOnly = true };
        Assert.True(
            authoring.UseRuntimeContentPackAsync(
                (
                    pack,
                    cancellationToken
                ) => worker.StageCompilationAsync(
                    identity,
                    project,
                    compilation,
                    start,
                    pack,
                    cancellationToken
                ).AsTask()
            ).GetAwaiter().GetResult()
        );
        reload.Dispose();
        endpoint.retirement.GetAwaiter().GetResult();
        return (info!.persistentID, tone.persistentID);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ScriptExecutionSceneSet CreateCompiledScene(
        ScriptCompilationResult compilation,
        EngineHost source,
        out Guid componentID
    ) {
        ScriptCodeDeployment module = Assert.Single(
            compilation.moduleDeployments,
            static candidate => candidate.scope == AssemblyScope.Runtime
        );
        _ = source.modules.Load(new DotNetModuleSource
        {
            artifactRootDirectory = Path.Combine(compilation.outputDirectory!, "AuthoringModules"),
            moduleName = module.moduleName,
            mainAssemblyPath = module.mainAssemblyPath
        });
        return SerializeAuthoredScene(source, out componentID);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ScriptExecutionSceneSet SerializeAuthoredScene(
        EngineHost source,
        out Guid componentID
    ) {
        using RuntimeSession session = source.CreateSession(new RuntimeSessionOptions());
        using IDisposable lifecycle = session.scenes.SuspendLifecycle();
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = session.scenes.LoadNewSceneAdditive("Missing checkpoint");
        Type type = source.types.GetSubTypesOf<GameBehavior>()
            .Select(source.types.Resolve)
            .Single(candidate => candidate.Name == "CheckpointBehavior");
        componentID = scene.CreateObject("Checkpoint").AddComponent(type).identity.persistentID;
        return new ScriptExecutionSceneSet(scene.identity.persistentID, [source.serialization.Serialize(scene)]);
    }

    private static (ScriptExecutionSceneSet sceneSet, byte[] content) CaptureSceneSet(
        string project,
        string trace
    ) {
        var assetSerializationContext = new AssetSerializationContext();
        string assetRoot = Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName;
        string assetPath = Path.Combine(assetRoot, "probe.txt");
        File.WriteAllText(assetPath, "worker text");
        using EngineHost source = ScriptExecutionTestHost.CreateHost();
        using EditorProject authoring = EditorProject.Open(project, source, ScriptExecutionTestHost.CreateLaunch().FileName);
        using RuntimeSession session = source.CreateSession(new RuntimeSessionOptions());
        using IDisposable suspension = session.scenes.SuspendLifecycle();
        using IDisposable scope = session.EnterExecutionScope();
        GameScene first = session.scenes.LoadNewSceneAdditive("First");
        GameScene second = session.scenes.LoadNewSceneAdditive("Active");
        ActivationProbe probe = first.CreateObject("Probe").AddComponent<ActivationProbe>();
        probe.trace = trace;
        probe.payload = new string('x', 1024 * 1024 + 1);
        probe.asset = authoring.assets.Load<TextAsset>(AssetPath.Project("probe.txt"));
        SerializationContext context = assetSerializationContext.Create(authoring.assets);
        var sceneSet = new ScriptExecutionSceneSet(
            second.identity.persistentID,
            [
                source.serialization.Serialize(first, context),
                source.serialization.Serialize(second, context)
            ]
        );
        string firstPack = ReadPackPath();
        byte[] content = File.ReadAllBytes(firstPack);
        File.SetLastWriteTimeUtc(firstPack, DateTime.UnixEpoch);
        DateTime retainedTime = File.GetLastWriteTimeUtc(firstPack);
        Assert.Equal(firstPack, ReadPackPath());
        Assert.Equal(retainedTime, File.GetLastWriteTimeUtc(firstPack));

        File.WriteAllText(assetPath, "changed text");
        authoring.assets.Rescan();
        string replacement = ReadPackPath();
        Assert.NotEqual(firstPack, replacement);
        Assert.False(File.Exists(firstPack));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(replacement)!));
        return (sceneSet, content);

        string ReadPackPath()
            => authoring.UseRuntimeContentPackAsync(static (
                path,
                _
            ) => Task.FromResult(path)).GetAwaiter().GetResult();
    }

    private static byte[] EmitProbe()
        => EmitProbe(
            "public sealed class WorkerProbe { public int value => 42; }",
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]
        );

    private static byte[] EmitProbe(
        string source,
        IEnumerable<MetadataReference> references
    ) {
        using var output = new MemoryStream();
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Inno.Execution.Probe",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        EmitResult result = compilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return output.ToArray();
    }

    private static byte[] EmitMissingProbe(
        string trace,
        int initialValue
    ) {
        string pathLiteral = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(trace, quote: true);
        string source = $$"""
        using Inno.Core.Serialization;
        using Inno.Scene;

        public sealed class CheckpointBehavior : GameBehavior
        {
            [SerializableProperty]
            public int state { get; set; } = {{initialValue}};

            protected override void Awake() => System.IO.File.WriteAllText({{pathLiteral}}, state.ToString());
        }
        """;
        string[] framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        IEnumerable<MetadataReference> references = framework
            .Concat([
                typeof(GameBehavior).Assembly.Location,
                typeof(SerializablePropertyAttribute).Assembly.Location,
                typeof(EngineObject).Assembly.Location
            ])
            .Distinct(StringComparer.Ordinal)
            .Select(static path => MetadataReference.CreateFromFile(path));
        return EmitProbe(source, references);
    }

    private static async Task<ScriptExecutionGeneration> StageFilesAsync(
        ProcessOwnedDirectory storage,
        byte[] image,
        bool corrupt
    ) {
        const string DLL = "Inno.Execution.Probe.dll";
        string digest = Convert.ToHexString(SHA256.HashData(image));
        byte[] candidate = (byte[])image.Clone();
        if (corrupt)
        {
            candidate[^1] ^= 1;
        }
        await File.WriteAllBytesAsync(Path.Combine(storage.directory, DLL), candidate);
        return new ScriptExecutionGeneration(
            digest,
            Guid.ParseExact(Path.GetFileName(storage.directory), "N"),
            new Dictionary<string, string> { [DLL] = digest },
            [new ScriptExecutionModule("Plugin.Probe", DLL, true, false, [], [], new Dictionary<string, bool>(), [])]
        );
    }

    private sealed class PlayTargetCompiler(GenerationCoordinator generations) : IGameContentCompiler
    {
        internal const string ARTIFACT = "TargetArtifacts/Shaders/test.shader";

        public BuildTargetID target { get; } = new("test");

        public async ValueTask CompileAsync(
            GameBuildContentContext context,
            CancellationToken cancellationToken
        ) {
            compilations++;
            Assert.False(generations.TryEnsureReady("publish while staging target artifacts"));
            string artifact = Path.Combine(context.outputDirectory, ARTIFACT);
            Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
            await File.WriteAllTextAsync(artifact, "compiled", cancellationToken);
        }

        internal int compilations { get; private set; }
    }

    private sealed class Pulse : IAudioClipSource
    {
        // Mono PCM16, 48 kHz, one sample.
        private readonly byte[] m_wave =
        [
            82, 73, 70, 70, 38, 0, 0, 0, 87, 65, 86, 69, 102, 109, 116, 32,
            16, 0, 0, 0, 1, 0, 1, 0, 128, 187, 0, 0, 0, 119, 1, 0, 2, 0, 16, 0,
            100, 97, 116, 97, 2, 0, 0, 0, 255, 127
        ];

        public string contentHash => Convert.ToHexString(SHA256.HashData(m_wave));

        public long length => m_wave.Length;

        public Stream OpenRead() => new MemoryStream(m_wave, writable: false);
    }

    private sealed class ActivationProbe : GameBehavior
    {
        [SerializableProperty]
        public string trace { get; set; } = string.Empty;

        [SerializableProperty]
        public string payload { get; set; } = string.Empty;

        [SerializableProperty]
        public TextAsset? asset { get; set; }

        [SerializableProperty]
        public int ticks { get; set; }

        protected override void Awake()
        {
            TextAsset resolved = asset ?? throw new InvalidOperationException("The worker could not resolve the scene asset.");
            File.WriteAllText(trace, $"Awake:{resolved.content}:{ticks}");
            if (ticks == 0)
            {
                File.WriteAllText(trace + ".simulation", $"{Runtime.Random.seed}\n");
            }
        }

        protected override void Update()
        {
            ticks++;
            if (ticks == 2)
            {
                SessionCoroutines.Start(this, Move());
            }

            System.Collections.IEnumerator Move()
            {
                GameScene destination = World.loadedScenes[1];
                World.MoveGameObjectToScene(gameObject, destination);
                World.SetSceneIndex(destination, 0);
                yield break;
            }
            if (payload.Length != 1024 * 1024 + 1 || ticks == 4 && gameObject.scene != World.activeScene)
            {
                throw new InvalidOperationException("The moved subtree was not restored.");
            }
            if (ticks is 3 or 4)
            {
                // Record actual voice admissions on both sides of the live handoff.
                using var device = new MutedAudioDevice();
                IAudioDevice output = device;
                var source = new Pulse();
                AudioClipHandle clip = output.CreateClip(
                    new AudioClipDescriptor(AudioCodecID.wav, AudioClipLoadMode.Decode, 1, 48_000, 1, source.length),
                    source
                );
                AudioBusHandle master = output.CreateBus(AudioBusID.master);
                if (!output.Play(clip, master, AudioPlayOptions.defaultValue).isValid || output.statistics.activeVoices != 1)
                {
                    throw new InvalidOperationException("The frame did not issue one voice.");
                }
                File.AppendAllText(trace + ".voices", $"{Time.frameCount},");
            }
            File.AppendAllText(trace + ".input", $"{Time.frameCount}:{Inno.Input.Input.snapshot.WasKeyPressed(KeyCode.A)}\n");
            File.WriteAllText(trace + ".fixed", $"{Math.Round(Time.fixedTime / Time.fixedDeltaTime)}");
            File.AppendAllText(trace, "|Update");
            File.AppendAllText(trace + ".simulation", $"{Time.frameCount}:{Runtime.Random.Range(0, int.MaxValue)}\n");
        }
    }

    private sealed class AuditionAuthoring : IScriptReloadCoordinator
    {
        public IGenerationChange? PrepareAuthoring(
            ScriptAuthoringSession session,
            AuthoringManifest manifest
        ) => null;

        public void AuthoringPublished(ScriptAuthoringSession session) {}

        public void RefreshDiagnostics() {}
    }
}
