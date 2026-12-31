using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Plugins;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class AuthoringWorkerTests : ScriptingPipelineFixture
{
    [Fact]
    public void LargeImportsRoundTripAndTransferFailuresLeaveTheSameWorkerUsable()
    {
        m_fixture.Write("Binary.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class BinaryImporter : IAuthoringImporter
            {
                public AuthoringImporter importer => new("sample.binary", [".sampledata"]);

                public byte[] Import(AuthoringSource source)
                    => source.content[0] == 1 ? new byte[65 * 1024 * 1024] : source.content;
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        int process = reload.authoring.processID!.Value;
        AssetPath path = AssetPath.Project("input.sampledata");
        string file = Path.Combine(m_fixture.projectRoot, "Assets", path.localPath);
        File.WriteAllBytes(file, new byte[49 * 1024 * 1024]);
        m_fixture.Rescan();
        Assert.Equal(49 * 1024 * 1024, m_fixture.assets.Load<BinaryAsset>(path).byteLength);
        Reject(new byte[65 * 1024 * 1024], "source request");
        Reject([1], "importer response");
        File.WriteAllBytes(file, [2, 3]);
        m_fixture.Rescan();
        Assert.Equal(2, m_fixture.assets.Load<BinaryAsset>(path).byteLength);
        Assert.Equal(process, reload.authoring.processID);

        void Reject(
            byte[] input,
            string operation
        ) {
            File.WriteAllBytes(file, input);
            m_fixture.Rescan();
            Assert.True(m_fixture.assets.TryGetInfo(path, out AssetInfo? info));
            Assert.Equal(AssetImportStatus.Failed, info!.status);
            Assert.Contains(info.diagnostics, message => message.Contains(operation, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void EditorAssetTransfersFitLargeBinaryInputsAndRejectOversizeWithoutSendingThem()
    {
        var codec = new AuthoringInputCodec();
        var properties = new byte[49 * 1024 * 1024];
        properties[0] = 0xFF;
        properties[^1] = 0x7F;
        var input = new AuthoringDependency(Guid.NewGuid(), Guid.NewGuid(), "plugin::预设.editor.txt", properties);
        byte[] encoded = codec.Encode(input);
        Assert.True(encoded.Length <= ScriptExecutionChannel.MESSAGE_LIMIT);
        AuthoringDependency result = Assert.IsType<AuthoringDependency>(codec.Decode(encoded));
        Assert.Equal(input.persistentID, result.persistentID);
        Assert.Equal(input.typeID, result.typeID);
        Assert.Equal(input.path, result.path);
        Assert.True(properties.AsSpan().SequenceEqual(result.properties));

        byte[] rejection = codec.Encode(input with { properties = new byte[ScriptExecutionChannel.MESSAGE_LIMIT] });
        Assert.True(rejection.Length <= ScriptExecutionChannel.MESSAGE_LIMIT);
        Assert.Throws<InvalidDataException>(() => codec.Decode(rejection));
        Assert.Null(codec.Decode(codec.Encode(null)));
    }

    [Fact]
    public void CancelingAStagedReplacementPreservesThePublishedGeneration()
    {
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        m_fixture.WriteVersionedBehavior(1);
        reload.Start();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        using Process current = Process.GetProcessById(reload.authoring.processID!.Value);
        m_fixture.WriteVersionedBehavior(2);
        Assert.True(m_fixture.CompilePending(reload).success);
        _ = reload.PreparePendingReloadAsync();
        Assert.True(reload.progress.canCancel);
        Assert.True(reload.CancelCompilation(reload.progress.operationID));
        Assert.ThrowsAny<OperationCanceledException>(() => reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.Equal(1, reload.authoring.workerCount);
        Assert.False(current.HasExited);
        Assert.Equal(current.Id, reload.authoring.processID);
    }

    [Fact]
    public void ShutdownReportsOwnerCleanupFailureAndReclaimsWorkerAfterExit()
    {
        m_fixture.Write("BrokenShutdown.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class BrokenShutdown : IAuthoringPanel, System.IDisposable
            {
                public AuthoringPanel panel => new("tests.shutdown", "Shutdown", false, []);

                public void Dispose() => throw new System.InvalidOperationException("extension cleanup failed");
            }
            """);
        m_fixture.Rescan();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        ScriptAuthoringSession session = reload.authoring;
        using Process previous = Process.GetProcessById(session.processID!.Value);
        reload.ReloadScripting();
        Assert.True(m_fixture.CompilePending(reload).success);
        Assert.True(reload.ApplyPendingReload());
        Assert.True(SpinWait.SpinUntil(() => reload.retirement.IsCompletedSuccessfully, TimeSpan.FromSeconds(15)));
        Assert.True(previous.HasExited);
        reload.ReconcileInputs();
        Assert.False(reload.isFaulted);
        Assert.Equal(1, session.workerCount);
        using Process process = Process.GetProcessById(session.processID!.Value);
        reload.Dispose();
        Assert.Null(session.manifest);
        Assert.Null(session.processID);
        AggregateException failure = Assert.Throws<AggregateException>(() =>
        {
            _ = reload.retirement.Wait(TimeSpan.FromSeconds(15));
        });
        Assert.Contains("extension cleanup failed", failure.ToString(), StringComparison.Ordinal);
        Assert.True(reload.isFaulted);
        Assert.True(process.HasExited);
        Assert.Equal(0, session.workerCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShutdownBoundsBothBusyRequestsAndOwnerCleanup(bool busy)
    {
        m_fixture.Write("Stalled.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class Stalled : IAuthoringHandler, System.IDisposable
            {
                public AuthoringCommand command => new("tests.stall", "Stall", "scene/properties", "scene/set-properties");

                public AuthoringEdit[] Execute(AuthoringQuery query)
                {
                    System.Threading.Thread.Sleep(60000);
                    return [];
                }

                public void Dispose() => System.Threading.Thread.Sleep(60000);
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        ScriptAuthoringSession session = reload.authoring;
        using Process process = Process.GetProcessById(session.processID!.Value);
        long revision = session.manifest!.revision;
        var query = new AuthoringQuery(revision, 1, Guid.NewGuid(), "[]", "6");
        Task<AuthoringEdit[]>? request = busy ? session.ExecuteAsync("tests.stall", query) : null;
        Assert.False(request?.IsCompleted ?? false);
        if (busy)
        {
            Task<string> queued = session.CaptureTextAsync(revision, "tests.wait");
            AggregateException expired = Assert.Throws<AggregateException>(() =>
            {
                _ = queued.Wait(TimeSpan.FromSeconds(5));
            });
            Assert.IsType<TimeoutException>(expired.GetBaseException());
            Assert.False(process.HasExited);
        }

        reload.Dispose();
        Assert.Null(session.manifest);
        Assert.False(process.HasExited);
        Assert.Equal(1, session.workerCount);
        Assert.False(reload.retirement.IsCompleted);
        AggregateException failure = Assert.Throws<AggregateException>(() =>
        {
            _ = reload.retirement.Wait(TimeSpan.FromSeconds(25));
        });
        TimeoutException timeout = Assert.IsType<TimeoutException>(Assert.Single(failure.Flatten().InnerExceptions));
        Assert.Contains($"generation {revision}", timeout.Message, StringComparison.Ordinal);
        Assert.Contains($"process {process.Id}", timeout.Message, StringComparison.Ordinal);
        Assert.True(reload.isFaulted);
        Assert.True(process.HasExited);
        Assert.Equal(0, session.workerCount);
        if (request is not null)
        {
            Assert.Throws<AggregateException>(() =>
            {
                _ = request.Wait(TimeSpan.FromSeconds(5));
            });
        }
    }

    [Fact]
    public void AuthoringAndExecutionWaitForTheSameReplacementUntilExit()
    {
        using var project = new PreviewExecutionProject(m_fixture);
        ScriptExecutionSupervisor execution = project.supervisor;
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        m_fixture.WriteVersionedBehavior(1);
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        int? published = reload.authoring.processID;
        var active = new ScriptExecutionIdentity(execution.productBuildID, Guid.NewGuid(), 1);
        ScriptExecutionIdentity next = active with { generation = 2 };
        Assert.True(Stage(active, first));
        Assert.True(execution.TryPublish(active, null));
        Assert.True(Stage(next, first));

        m_fixture.WriteVersionedBehavior(2);
        ScriptCompilationResult second = m_fixture.CompilePending(reload);
        Assert.True(second.success, FormatDiagnostics(second));
        Task staging = reload.PreparePendingReloadAsync();
        Assert.True(SpinWait.SpinUntil(() => reload.authoring.workerCount == 2, TimeSpan.FromSeconds(5)));
        ScriptWorkerBudget budget = reload.authoring.workerBudget;
        ScriptWorkerBudgetStatistics pending = budget.GetStatistics();
        Assert.Equal(3, pending.capacity);
        Assert.Equal(3, pending.inUse);
        Assert.Equal(3, pending.peak);
        Assert.Equal(1, pending.queued);
        Assert.Equal("Authoring", pending.authoring.role);
        Assert.Equal(1, pending.authoring.inUse);
        Assert.Equal(1, pending.authoring.queued);
        Assert.Equal("Shared replacement", pending.authoring.waitReason);
        Assert.Equal("Execution", pending.execution.role);
        Assert.Equal(2, pending.execution.capacity);
        Assert.Equal(2, pending.execution.inUse);
        Assert.Equal(2, pending.execution.peak);
        Assert.Empty(pending.execution.waitReason);
        Assert.False(staging.IsCompleted);
        Assert.Equal(published, reload.authoring.processID);
        AdvanceActive();
        RetireCandidate();
        Assert.True(SpinWait.SpinUntil(() => staging.IsCompleted, TimeSpan.FromSeconds(15)));
        Assert.True(staging.IsCompletedSuccessfully, staging.Exception?.ToString());

        using var stop = new CancellationTokenSource();
        Task<bool> blocked = execution.StageCompilationAsync(next, project.projectDirectory, first, stop.Token).AsTask();
        AdvanceActive();
        Assert.False(blocked.IsCompleted);
        Assert.Equal(2, project.launchCount);
        ScriptWorkerBudgetStatistics waiting = budget.GetStatistics();
        Assert.Equal(2, waiting.authoring.inUse);
        Assert.Equal(2, waiting.authoring.peak);
        Assert.Empty(waiting.authoring.waitReason);
        Assert.Equal(1, waiting.execution.inUse);
        Assert.Equal(1, waiting.execution.queued);
        Assert.Equal("Shared replacement", waiting.execution.waitReason);
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => blocked.GetAwaiter().GetResult());
        ScriptWorkerBudgetStatistics canceled = budget.GetStatistics();
        Assert.Equal(0, canceled.queued);
        Assert.Empty(canceled.execution.waitReason);
        Assert.Equal(waiting.rejected + 1, canceled.rejected);
        Assert.Equal(waiting.execution.rejected + 1, canceled.execution.rejected);
        Assert.Equal(waiting.authoring.rejected, canceled.authoring.rejected);
        Assert.True(execution.HasAuthority(active));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.NotEqual(published, reload.authoring.processID);
        Assert.True(Stage(next, second));
        Assert.Equal(3, project.launchCount);
        RetireCandidate();
        Assert.Equal(2, budget.GetStatistics().inUse);

        void AdvanceActive() => Assert.True(execution.AdvanceFrameAsync(active, 1f / 60f).AsTask().GetAwaiter().GetResult());

        void RetireCandidate() => Assert.True(execution.RetireInactiveAsync().AsTask().GetAwaiter().GetResult());

        bool Stage(
            ScriptExecutionIdentity identity,
            ScriptCompilationResult compilation
        ) => execution.StageCompilationAsync(identity, project.projectDirectory, compilation).AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public void ThirdWorkerWaitsForAClaimAndShutdownDrainsAllLeases()
    {
        m_fixture.Write("Delayed.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class Delayed : IAuthoringPanel, System.IDisposable
            {
                public AuthoringPanel panel => new("tests.delayed", "Delayed", false, []);

                public void Dispose() => System.Threading.Thread.Sleep(5000);
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptAuthoringSession session = reload.authoring;
        using Process first = Publish();
        using Process second = Publish();
        Assert.Equal(2, session.workerCount);

        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Task third = reload.PreparePendingReloadAsync();
        Assert.False(SpinWait.SpinUntil(() => third.IsCompleted, TimeSpan.FromMilliseconds(250)));
        Assert.Equal(2, session.workerCount);
        ScriptWorkerRoleStatistics pending = session.workerBudget.GetStatistics().authoring;
        Assert.Equal(2, pending.capacity);
        Assert.Equal(2, pending.inUse);
        Assert.Equal(1, pending.queued);
        Assert.Equal("Role capacity", pending.waitReason);
        Assert.Equal(second.Id, session.processID);
        Stopwatch shutdown = Stopwatch.StartNew();
        reload.Dispose();
        Assert.Null(session.processID);
        Assert.False(first.HasExited);
        Assert.False(second.HasExited);

        string directory = result.outputDirectory!;
        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddDays(-10));
        m_fixture.compiler.CollectArtifacts([]);
        Assert.True(Directory.Exists(directory));
        CompleteUnloadVerification(reload);
        Assert.True(shutdown.Elapsed >= TimeSpan.FromSeconds(5));
        Assert.True(third.IsCanceled);
        Assert.True(first.HasExited);
        Assert.True(second.HasExited);
        Assert.Equal(0, session.workerCount);
        ScriptWorkerRoleStatistics retired = session.workerBudget.GetStatistics().authoring;
        Assert.Equal(0, retired.inUse);
        Assert.Equal(2, retired.peak);
        Assert.Equal(0, retired.queued);
        Assert.Equal(pending.rejected + 1, retired.rejected);
        Assert.Empty(retired.waitReason);
        m_fixture.compiler.CollectArtifacts([]);
        Assert.False(Directory.Exists(directory));

        Process Publish()
        {
            ScriptCompilationResult compilation = m_fixture.CompilePending(reload);
            Assert.True(compilation.success, FormatDiagnostics(compilation));
            Assert.True(reload.ApplyPendingReload());
            return Process.GetProcessById(session.processID!.Value);
        }
    }

    [Fact]
    public void PluginContributionsAreIsolatedAndCommandsAreRevokedAtPublication()
    {
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        Install("Initial");
        Publish();
        ScriptAuthoringSession session = reload.authoring;
        using Process previous = Process.GetProcessById(session.processID!.Value);
        Assert.NotEqual(Environment.ProcessId, previous.Id);
        AuthoringManifest initial = session.manifest!;
        Assert.Equal("Initial", Assert.Single(initial.commands).title);
        Assert.Equal("sample.data", Assert.Single(initial.importers).id);
        Assert.All(initial.types, fact =>
            Assert.DoesNotContain(m_fixture.host.types.current.types, type => type.stableID == fact.id));
        var query = new AuthoringQuery(initial.revision, 1, Guid.NewGuid(), "[]", "6");
        Assert.Equal(new AuthoringEdit("value", "6"), Assert.Single(Execute()));
        AuthoringEdit[] Execute() => session.ExecuteAsync("sample.edit", query).GetAwaiter().GetResult();
        AssetPath path = AssetPath.Project("Content/demo.sampledata");
        m_fixture.Write("Content/demo.sampledata", "12345");
        m_fixture.Rescan();
        Assert.Equal(4, m_fixture.assets.Load<BinaryAsset>(path).byteLength);
        Install("Replacement");
        Publish();
        Assert.False(reload.retirement.IsCompleted);
        Assert.False(previous.HasExited);
        Assert.Equal(2, session.workerCount);
        Assert.Throws<InvalidOperationException>(() => Execute());
        AuthoringQuery current = query with { generation = session.manifest!.revision };
        Assert.Equal(new AuthoringEdit("value", "6"), Assert.Single(ExecuteCurrent()));
        AuthoringEdit[] ExecuteCurrent() => session.ExecuteAsync("sample.edit", current).GetAwaiter().GetResult();
        BinaryAsset asset = m_fixture.assets.Load<BinaryAsset>(path);
        Assert.Equal(5, asset.byteLength);
        Assert.False(previous.HasExited);
        Assert.Equal("Replacement", Assert.Single(session.manifest!.commands).title);
        CompleteUnloadVerification(reload);
        Assert.True(previous.HasExited);
        Assert.Equal(1, session.workerCount);
        Assert.Equal("Replacement", Assert.Single(session.manifest!.commands).title);
        Assert.Throws<InvalidOperationException>(() => Execute());
        m_fixture.Write("Content/broken.sampledata", "broken");
        m_fixture.Rescan();
        Assert.False(m_fixture.assets.TryLoad<BinaryAsset>(AssetPath.Project("Content/broken.sampledata"), out _));
        Assert.Equal(new AuthoringEdit("value", "6"), Assert.Single(ExecuteCurrent()));
        using Process replacement = Process.GetProcessById(session.processID!.Value);
        string package = Path.Combine(m_fixture.projectRoot, "Plugins", "example.iplugin");
        string disabled = package + ".disabled";
        File.Move(package, disabled);
        Publish();
        CompleteUnloadVerification(reload);
        Assert.True(replacement.HasExited);
        Assert.Empty(session.manifest!.commands);
        Assert.Empty(session.manifest.importers);
        Assert.Empty(m_fixture.activePlugins);
        File.Move(disabled, package);
        Publish();
        Assert.Equal("Replacement", Assert.Single(session.manifest!.commands).title);
        Assert.Equal("sample.data", Assert.Single(session.manifest.importers).id);
        using Process enabled = Process.GetProcessById(session.processID!.Value);
        File.Delete(package);
        Publish();
        CompleteUnloadVerification(reload);
        Assert.True(enabled.HasExited);
        Assert.Empty(session.manifest!.commands);
        Assert.Empty(session.manifest.importers);
        Assert.Empty(m_fixture.activePlugins);

        void Publish()
        {
            Assert.True(m_fixture.RefreshPlugins());
            ScriptCompilationResult result = m_fixture.CompilePendingPluginReload(reload);
            Assert.True(result.success, FormatDiagnostics(result));
            Assert.True(reload.ApplyPendingReload());
        }

        void Install(string title)
        {
            string source = $$"""
                using InnoEditor.Authoring;

                public sealed class Example : IAuthoringHandler, IAuthoringImporter, System.IDisposable
                {
                    public AuthoringCommand command => new("sample.edit", "{{title}}", "scene/properties", "scene/set-properties");

                    public AuthoringImporter importer => new("sample.data", [".sampledata"]);

                    public AuthoringEdit[] Execute(AuthoringQuery query) => [new("value", query.input)];

                    public byte[] Import(AuthoringSource source)
                    {
                        if (source.path.EndsWith("broken.sampledata"))
                        {
                            throw new System.InvalidOperationException("Rejected source");
                        }
                        return command.title == "Initial" ? source.content[..^1] : source.content;
                    }

                    public void Dispose()
                    {
                        if (command.title == "Initial")
                        {
                            System.Threading.Thread.Sleep(5000);
                        }
                    }
                }
                """;
            WritePluginPackage(
                m_fixture.projectRoot,
                "example.iplugin",
                m_fixture.host.serialization,
                new PluginManifest { pluginId = "example.authoring", displayName = title },
                new Dictionary<string, byte[]>
                {
                    ["Assets/Example.editor.cs"] = Encoding.UTF8.GetBytes(source),
                    ["Assets/Example.editor.cs.imeta"] = CreateScriptSourceMeta(
                        m_fixture.host.serialization,
                        Guid.Parse("782fc5bf-29f4-411f-8628-effcfe515a40")
                    )
                }
            );
        }
    }
}
