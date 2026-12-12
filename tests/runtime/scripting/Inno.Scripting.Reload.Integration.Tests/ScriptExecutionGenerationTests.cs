using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Inno.Assets;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.Project;
using Inno.Editor.ScriptExecution;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

public sealed class ScriptExecutionGenerationTests
{
    [Fact]
    public void APrivateWorkerLaunchAuthenticatesBeforeCreatingItsHost()
        => Assert.Throws<InvalidDataException>(() => EditorScriptExecution.Run(
            ScriptExecutionTestHost.buildID,
            Path.GetTempPath(),
            static () => throw new InvalidOperationException("An unauthenticated launch created an engine host."),
            static (
                _,
                _
            ) => throw new InvalidOperationException("An unauthenticated launch loaded a script module."),
            CancellationToken.None
        ));

    [Fact]
    public async Task CandidateRestoresAnOrderedSceneSetBeforeItCanBePublished()
    {
        string project = Directory.CreateTempSubdirectory("InnoExecutionWorld").FullName;
        string root = Path.Combine(project, "Library", "Artifacts", "ScriptExecution");
        Guid build = ScriptExecutionTestHost.buildID;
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
            Assert.True(await StageAsync(first, sceneSet));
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
            Assert.True(await StageAsync(third, sceneSet, checkpoint: checkpoint));
            Assert.True(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.False(supervisor.TryPublish(third, first));
            Assert.True(supervisor.HasAuthority(first));
            checkpoint = Assert.IsType<ScriptExecutionCheckpoint>(await supervisor.CaptureCheckpointAsync(first));
            Assert.True(await supervisor.RefreshHandoffAsync(third, checkpoint));
            Assert.Equal("Awake:worker text:0|Update|Update|Update", await File.ReadAllTextAsync(trace));
            Assert.True(supervisor.TryPublish(third, first));
            Assert.False(await supervisor.AdvanceFrameAsync(first, 0.02f));
            Assert.Null(await supervisor.CaptureCheckpointAsync(first));
            Assert.True(await supervisor.AdvanceFrameAsync(third, 0.02f));
            Assert.Equal("Awake:worker text:3|Update", await File.ReadAllTextAsync(trace));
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

    private static (ScriptExecutionSceneSet sceneSet, byte[] content) CaptureSceneSet(
        string project,
        string trace
    ) {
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
        probe.asset = authoring.assets.Load<TextAsset>(AssetPath.Project("probe.txt"));
        SerializationContext context = AssetSerializationContext.Create(authoring.assets);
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
    {
        using var output = new MemoryStream();
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Inno.Execution.Probe",
            [CSharpSyntaxTree.ParseText("public sealed class WorkerProbe { public int value => 42; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        Assert.True(compilation.Emit(output).Success);
        return output.ToArray();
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

    private sealed class ActivationProbe : GameBehavior
    {
        [SerializableProperty]
        public string trace { get; set; } = string.Empty;

        [SerializableProperty]
        public TextAsset? asset { get; set; }

        [SerializableProperty]
        public int ticks { get; set; }

        protected override void Awake()
        {
            TextAsset resolved = asset ?? throw new InvalidOperationException("The worker could not resolve the scene asset.");
            File.WriteAllText(trace, $"Awake:{resolved.content}:{ticks}");
        }

        protected override void Update()
        {
            ticks++;
            File.AppendAllText(trace, "|Update");
        }
    }
}
