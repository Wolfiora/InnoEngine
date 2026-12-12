using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.ScriptExecution;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

public sealed class ScriptExecutionGenerationTests
{
    [Fact]
    public Task APrivateWorkerLaunchAuthenticatesBeforeCreatingItsHost()
        => Assert.ThrowsAsync<InvalidDataException>(() => EditorScriptExecution.RunAsync(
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
        byte[] image = EmitProbe();
        ScriptExecutionSceneSet sceneSet = CaptureSceneSet();
        try
        {
            await using var supervisor = new ScriptExecutionSupervisor(
                build,
                () => ScriptExecutionTestHost.CreateLaunch("--load-closure", project)
            );
            Assert.True(await StageAsync(first, sceneSet));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => StageAsync(second, sceneSet with { activeSceneID = Guid.NewGuid() })
            );
            Assert.False(supervisor.TryPublish(second, first));
            Assert.True(supervisor.HasAuthority(first));

            async Task<bool> StageAsync(
                ScriptExecutionIdentity identity,
                ScriptExecutionSceneSet state
            ) {
                ProcessOwnedDirectory directory = await ProcessOwnedDirectory.CreateAsync(root);
                ScriptExecutionGeneration generation = await StageFilesAsync(directory, image, corrupt: false);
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
            Assert.True(await supervisor.StageAsync(first, valid, accepted.PrepareAsync));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));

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
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    private static ScriptExecutionSceneSet CaptureSceneSet()
    {
        using EngineHost source = ScriptExecutionTestHost.CreateHost();
        using RuntimeSession session = source.CreateSession(new RuntimeSessionOptions());
        using IDisposable suspension = session.scenes.SuspendLifecycle();
        using IDisposable scope = session.EnterExecutionScope();
        GameScene first = session.scenes.LoadNewSceneAdditive("First");
        GameScene second = session.scenes.LoadNewSceneAdditive("Active");
        _ = first.CreateObject("Probe").AddComponent<ActivationProbe>();
        return new ScriptExecutionSceneSet(
            second.identity.persistentID,
            [
                source.serialization.Serialize(first, SerializationContext.empty),
                source.serialization.Serialize(second, SerializationContext.empty)
            ]
        );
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
        protected override void Awake()
            => throw new InvalidOperationException("Scene callbacks ran before publication.");
    }
}
