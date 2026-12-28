using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

[Collection(nameof(ScriptProcessCollection))]
public sealed class ScriptExecutionSupervisorTests
{
    [Fact]
    public async Task CanceledFrameRevokesAuthorityAndRequiresExitBeforeReleasingTheLease()
    {
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        var oldLease = new WorkerLease(first.generation);
        var newLease = new WorkerLease(second.generation);
        using var cancellation = new CancellationTokenSource();
        await using var supervisor = new ScriptExecutionSupervisor(
            build,
            () => ScriptExecutionTestHost.CreateLaunch("--hang-after-ready")
        );
        Assert.True(await supervisor.StageAsync(first, oldLease, oldLease.PrepareAsync));
        Assert.True(supervisor.TryPublish(first, expectedActive: null));
        Assert.True(await supervisor.StageAsync(second, newLease, newLease.PrepareAsync));

        Task<bool> frame = supervisor.AdvanceFrameAsync(first, 0.02f, cancellationToken: cancellation.Token).AsTask();
        Assert.False(supervisor.TryPublish(second, first));
        Assert.False(await supervisor.AdvanceFrameAsync(first, 0.02f));
        Assert.False(await supervisor.RetireSessionAsync(first.sessionID));
        Assert.True(supervisor.HasAuthority(first));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => frame);

        Assert.True(oldLease.disposedAfterExit);
        Assert.False(supervisor.HasAuthority(first));
        var staleLease = new WorkerLease(first.generation);
        Assert.False(await supervisor.StageAsync(first, staleLease, staleLease.PrepareAsync));
        Assert.True(staleLease.disposedAfterExit);
        Assert.True(supervisor.TryPublish(second, expectedActive: null));
    }

    [Fact]
    public async Task PublicationAndSessionRetirementReclaimSlotsAfterExit()
    {
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        ScriptExecutionIdentity third = first with { generation = 3 };
        var next = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        var oldLease = new WorkerLease(first.generation);
        var newLease = new WorkerLease(second.generation);
        var blockedLease = new WorkerLease(third.generation);
        var candidateLease = new WorkerLease(third.generation);
        var nextLease = new WorkerLease(next.generation);
        var supervisor = new ScriptExecutionSupervisor(build, () => ScriptExecutionTestHost.CreateLaunch("--hang-after-ready"));
        try
        {
            Assert.True(await supervisor.StageAsync(first, oldLease, oldLease.PrepareAsync));
            Assert.False(supervisor.HasAuthority(first));
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            Assert.True(await supervisor.StageAsync(second, newLease, newLease.PrepareAsync));
            Assert.NotEqual(oldLease.pid, newLease.pid);
            Assert.True(supervisor.HasAuthority(first));
            Assert.False(supervisor.HasAuthority(second));
            Assert.False(supervisor.TryPublish(second, expectedActive: null));
            Assert.False(await supervisor.StageAsync(third, blockedLease, blockedLease.PrepareAsync));
            Assert.True(blockedLease.disposedAfterExit);

            Assert.True(supervisor.TryPublish(second, first));
            Assert.False(supervisor.HasAuthority(first));
            Assert.True(supervisor.HasAuthority(second));
            await oldLease.retired.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(oldLease.disposedAfterExit);
            Assert.True(ScriptExecutionTestHost.IsRunning(newLease.pid));
            Assert.True(await supervisor.StageAsync(third, candidateLease, candidateLease.PrepareAsync));

            Task<bool> retirement = supervisor.RetireSessionAsync(first.sessionID).AsTask();
            Assert.False(supervisor.HasAuthority(second));
            Assert.False(await supervisor.AdvanceFrameAsync(second, 0.02f));
            Assert.True(await retirement);
            Assert.True(newLease.disposedAfterExit);
            Assert.True(candidateLease.disposedAfterExit);

            Assert.True(await supervisor.StageAsync(next, nextLease, nextLease.PrepareAsync));
            Assert.True(supervisor.TryPublish(next, expectedActive: null));
            Assert.True(await supervisor.RetireSessionAsync(first.sessionID));
            Assert.True(supervisor.HasAuthority(next));
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
        Assert.False(supervisor.HasAuthority(next));
        Assert.True(nextLease.disposedAfterExit);
    }

    [Fact]
    public async Task ExitedWorkerLosesAuthorityAndItsSlotCanBeReplaced()
    {
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        var failed = new WorkerLease(first.generation);
        var replacement = new WorkerLease(second.generation);
        await using var supervisor = new ScriptExecutionSupervisor(build, () => ScriptExecutionTestHost.CreateLaunch());
        Assert.True(await supervisor.StageAsync(first, failed, failed.PrepareAsync));
        Assert.True(supervisor.TryPublish(first, expectedActive: null));
        Assert.True(supervisor.HasAuthority(first));
        using (Process process = Process.GetProcessById(failed.pid))
        {
            process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.False(supervisor.HasAuthority(first));
        Assert.False(failed.disposedAfterExit);
        Assert.True(await supervisor.StageAsync(second, replacement, replacement.PrepareAsync));
        Assert.True(supervisor.TryPublish(second, first));
        Assert.True(await supervisor.RetireInactiveAsync());
        Assert.True(failed.disposedAfterExit);
        Assert.True(supervisor.HasAuthority(second));
    }

    [Fact]
    public async Task StandbyWorkerServesTheNextStagingAndIsReplaced()
    {
        Guid build = ScriptExecutionTestHost.buildID;
        var first = new ScriptExecutionIdentity(build, Guid.NewGuid(), 1);
        ScriptExecutionIdentity second = first with { generation = 2 };
        var firstLease = new WorkerLease(first.generation);
        var secondLease = new WorkerLease(second.generation);
        int launches = 0;
        var supervisor = new ScriptExecutionSupervisor(
            build,
            () =>
            {
                launches++;
                return ScriptExecutionTestHost.CreateLaunch();
            }
        );
        try
        {
            supervisor.PrepareStandby();
            supervisor.PrepareStandby();
            Assert.Equal(1, launches);

            Assert.True(await supervisor.StageAsync(first, firstLease, firstLease.PrepareAsync));
            Assert.Equal(2, launches);
            Assert.True(supervisor.TryPublish(first, expectedActive: null));
            Assert.True(await supervisor.StageAsync(second, secondLease, secondLease.PrepareAsync));
            Assert.Equal(3, launches);
            Assert.NotEqual(firstLease.pid, secondLease.pid);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
        Assert.True(firstLease.disposedAfterExit);
        Assert.True(secondLease.disposedAfterExit);
        supervisor.PrepareStandby();
        Assert.Equal(3, launches);
    }

    private sealed class WorkerLease(long generation) : IDisposable
    {
        private readonly TaskCompletionSource m_retired = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            disposedAfterExit = pid == 0 || !ScriptExecutionTestHost.IsRunning(pid);
            m_retired.TrySetResult();
        }

        internal int pid { get; private set; }

        internal bool disposedAfterExit { get; private set; }

        internal Task retired => m_retired.Task;

        internal async Task PrepareAsync(
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            byte[] ready = Assert.IsType<byte[]>(await channel.ReadAsync(cancellationToken));
            Assert.Equal(generation, BinaryPrimitives.ReadInt64LittleEndian(ready.AsSpan(sizeof(int))));
            pid = BinaryPrimitives.ReadInt32LittleEndian(ready);
            Assert.True(ScriptExecutionTestHost.IsRunning(pid));
        }
    }
}
