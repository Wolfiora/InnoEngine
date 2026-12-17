using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Execution;

namespace Inno.Core.Jobs.Tests;

[Collection(nameof(JobResourceManagerTests))]
public sealed class JobResourceManagerTests
{
    private readonly JobResourceManager m_jobs = JobResourceManager.instance;
    private readonly TimeSpan m_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void IsolatedToolsShareCapacityWithoutAcquiringProcessPolicy()
    {
        var isolated = new AssemblyLoadContext("Jobs tool client", isCollectible: true);
        JobComputeStatistics original = m_jobs.GetComputeStatistics();
        try
        {
            Assembly jobs = isolated.LoadFromAssemblyPath(typeof(JobResourceClient).Assembly.Location);
            object client = jobs.CreateInstance(typeof(JobResourceClient).FullName!)!;
            Type owner = jobs.GetType(typeof(JobResourceManager).FullName!, throwOnError: true)!;
            TargetInvocationException failure = Assert.Throws<TargetInvocationException>(
                () => owner.GetProperty(nameof(JobResourceManager.instance))!.GetValue(null)
            );
            Assert.IsType<InvalidOperationException>(failure.GetBaseException());

            m_jobs.ConfigureCompute(1, isPlaying: !original.isPlaying);
            object statistics = client.GetType().GetMethod(nameof(JobResourceClient.GetComputeStatistics))!.Invoke(client, null)!;
            Assert.Equal(1, statistics.GetType().GetProperty(nameof(JobComputeStatistics.capacity))!.GetValue(statistics));
            object? playing = statistics.GetType().GetProperty(nameof(JobComputeStatistics.isPlaying))!.GetValue(statistics);
            Assert.Equal(!original.isPlaying, playing);
        }
        finally
        {
            m_jobs.ConfigureCompute(original.capacity, original.isPlaying);
            isolated.Unload();
        }
    }

    [Fact]
    public async Task OneUnitAlternatesWorkersAndQueuedRequestsWhileOwnersCanHelp()
    {
        JobComputeStatistics original = m_jobs.GetComputeStatistics();
        m_jobs.ConfigureCompute(0, isPlaying: true);
        try
        {
            using ProcessComputeLease process = await m_jobs.AcquireProcessComputeAsync("Compiler", m_jobs.processCapacity);
            Assert.Equal(1, process.quota);
            using var frame = new JobScheduler(JobExecutionMode.WorkerPool, new JobSchedulerOptions { workerCount = 2 });
            frame.BeginFrame();
            int owner = Environment.CurrentManagedThreadId;
            int helper = 0;
            JobHandle job = frame.Schedule(() => helper = Environment.CurrentManagedThreadId);
            Task<int> background = m_jobs.RunAsync(() => m_jobs.GetComputeStatistics().inUse);
            JobComputeStatistics busy = m_jobs.GetComputeStatistics();
            Assert.Equal(1, busy.capacity);
            Assert.Equal(1, busy.inUse);
            Assert.Equal(2, busy.queued);
            Assert.Equal(1, busy.roles.Single(static role => role.role == "Compiler").inUse);
            Assert.All(busy.roles.Where(static role => role.queued > 0), static role => Assert.NotEmpty(role.waitReason));
            frame.Complete(job);
            Assert.Equal(owner, helper);

            using var ran = new ManualResetEventSlim();
            frame.Schedule(() =>
            {
                Assert.Equal(1, m_jobs.GetComputeStatistics().roles.Single(static role => role.role == "Frame").inUse);
                ran.Set();
            });
            process.Dispose();
            process.Dispose();
            Assert.True(ran.Wait(m_timeout));
            frame.EndFrame();
            frame.Dispose();

            Assert.Equal(1, await background.WaitAsync(m_timeout));
            Assert.Equal(0, m_jobs.GetComputeStatistics().inUse);
            Assert.Equal(0, m_jobs.GetComputeStatistics().queued);
        }
        finally
        {
            m_jobs.ConfigureCompute(original.capacity, original.isPlaying);
        }
    }

    [Fact]
    public async Task ResizingReevaluatesQueuedChildGrantsAndCancellationUnblocksTheNextRequest()
    {
        JobComputeStatistics original = m_jobs.GetComputeStatistics();
        m_jobs.ConfigureCompute(int.MaxValue, isPlaying: false);
        try
        {
            using ProcessComputeLease first = await m_jobs.AcquireProcessComputeAsync("Compiler", m_jobs.processCapacity);
            Assert.Equal(Math.Min(m_jobs.maximumComputeCapacity, m_jobs.processCapacity), first.quota);
            using var cancellation = new CancellationTokenSource();
            Task<ProcessComputeLease> canceled = m_jobs.AcquireProcessComputeAsync(
                "Compiler",
                m_jobs.processCapacity,
                cancellation.Token
            ).AsTask();
            Task<ProcessComputeLease> next = m_jobs.AcquireProcessComputeAsync("Compiler", m_jobs.processCapacity).AsTask();
            Task<int> later = m_jobs.RunAsync(static () => 7);
            m_jobs.ConfigureCompute(2, isPlaying: true);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.WaitAsync(m_timeout));
            Assert.False(next.IsCompleted);
            Assert.Equal(first.quota, m_jobs.GetComputeStatistics().inUse);
            first.Dispose();
            using ProcessComputeLease second = await next.WaitAsync(m_timeout);
            Assert.Equal(1, second.quota);
            Assert.False(later.IsCompleted);
            JobComputeStatistics busy = m_jobs.GetComputeStatistics();
            Assert.True(busy.isPlaying);
            Assert.Equal(1, busy.queued);
            Assert.True(busy.peak >= first.quota);
            await m_jobs.RunShutdownAsync(static () => Task.CompletedTask).WaitAsync(m_timeout);
            second.Dispose();
            Assert.Equal(7, await later.WaitAsync(m_timeout));

            await m_jobs.RunIOAsync(async () =>
            {
                using ProcessComputeLease nested = await m_jobs.AcquireProcessComputeAsync("Compiler", m_jobs.processCapacity);
                Assert.Equal(1, nested.quota);
            }).WaitAsync(m_timeout);
        }
        finally
        {
            m_jobs.ConfigureCompute(original.capacity, original.isPlaying);
        }
    }

    [Fact]
    public async Task DispatchFlowsAuthorizedSlotsWithoutUnrelatedAmbientState()
    {
        var ambient = new AsyncLocal<string?> { Value = "unrelated" };
        var slot = new ExecutionSlot<string>("owner");
        using IDisposable scope = slot.Enter("authorized");
        await m_jobs.RunAsync(Check);
        await m_jobs.RunIOAsync(async () =>
        {
            await Task.Yield();
            Check();
        });
        await m_jobs.ForEachAsync([1, 2], new ParallelOptions(), async (
            _,
            _
        ) =>
        {
            await Task.Yield();
            Check();
        });
        Task isolated;
        using (ExecutionContext.SuppressFlow())
        {
            m_jobs.ForEach([1], new ParallelOptions(), value => Assert.False(slot.TryGet(out _)));
            isolated = m_jobs.RunAsync(() => Assert.False(slot.TryGet(out _)));
        }
        await isolated;
        Assert.Equal("unrelated", ambient.Value);
        Assert.Equal("authorized", slot.current);

        void Check()
        {
            Assert.Null(ambient.Value);
            Assert.Equal("authorized", slot.current);
        }
    }

    [Fact]
    public async Task SaturatedBackgroundCancelsQueuedWorkWhileFramesAndShutdownAdvance()
    {
        Assert.Same(m_jobs, JobResourceManager.instance);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int remaining = m_jobs.computeCapacity;
        Task[] work = Enumerable.Range(0, remaining).Select(_ => m_jobs.RunAsync(() =>
        {
            if (Interlocked.Decrement(ref remaining) == 0) entered.SetResult();

            Assert.True(release.Wait(m_timeout));
        })).ToArray();
        try
        {
            await entered.Task.WaitAsync(m_timeout);
            using var cancellation = new CancellationTokenSource();
            bool ran = false;
            Task queued = m_jobs.RunAsync(() => ran = true, cancellation.Token);
            Task io = m_jobs.RunIOAsync(() => Task.FromResult(ran = true), cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(m_timeout));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => io.WaitAsync(m_timeout));
            Assert.False(ran);
            int recorded = 0;
            m_jobs.ForEach([1, 2], new ParallelOptions(), value => recorded += value);
            Assert.Equal(3, recorded);
            await m_jobs.RunShutdownAsync(() => Task.CompletedTask).WaitAsync(m_timeout);
            using var frame = new JobScheduler(JobExecutionMode.SingleThread);
            frame.BeginFrame();
            frame.Schedule(() => recorded++);
            frame.EndFrame();
            Assert.Equal(4, recorded);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(work).WaitAsync(m_timeout);
        }
    }

    [Fact]
    public async Task AdmissionRejectsExcessWaitingIOAndRecoversAfterDrain()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task> pending = [];
        try
        {
            for (int index = 0; index < m_jobs.admissionCapacity; index++)
            {
                pending.Add(m_jobs.RunIOAsync(() => release.Task));
            }
            long rejected = m_jobs.GetComputeStatistics().rejected;
            Assert.Throws<InvalidOperationException>(() =>
            {
                _ = m_jobs.RunIOAsync(() => Task.CompletedTask);
            });
            Assert.Equal(rejected + 1, m_jobs.GetComputeStatistics().rejected);
            await m_jobs.RunAsync(() => 7).WaitAsync(m_timeout);
        }
        finally
        {
            release.SetResult();
            await Task.WhenAll(pending).WaitAsync(m_timeout);
        }
        await m_jobs.RunIOAsync(() => Task.CompletedTask).WaitAsync(m_timeout);
    }

    [Fact]
    public async Task PendingIOYieldsAllComputePermitsAndPostsBoundedOwnerCompletions()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int remaining = m_jobs.computeCapacity + 1;
        Task[] waits = Enumerable.Range(0, remaining).Select(_ => m_jobs.RunIOAsync(async () =>
        {
            if (Interlocked.Decrement(ref remaining) == 0) started.SetResult();

            await release.Task;
        })).ToArray();
        try
        {
            await started.Task.WaitAsync(m_timeout);
            Assert.Equal(7, await m_jobs.RunAsync(() => 7).WaitAsync(m_timeout));
        }
        finally
        {
            release.SetResult();
            await Task.WhenAll(waits).WaitAsync(m_timeout);
        }

        await m_jobs.RunAsync(() =>
        {
            using var frame = new JobScheduler(JobExecutionMode.SingleThread, new JobSchedulerOptions { mainThreadDrainBudget = 1 });
            int owner = Environment.CurrentManagedThreadId;
            List<int> completions = [];
            using DedicatedThreadLease worker = m_jobs.StartThread("owner-queue", () =>
            {
                frame.EnqueueMainThread(() => completions.Add(Environment.CurrentManagedThreadId));
                frame.EnqueueMainThread(() => completions.Add(Environment.CurrentManagedThreadId));
            });
            Assert.True(worker.Join(m_timeout));
            frame.DrainMainThreadQueue();
            Assert.Equal([owner], completions);
            frame.DrainMainThreadQueue();
            Assert.Equal([owner, owner], completions);
        }).WaitAsync(m_timeout);
    }

    [Fact]
    public async Task SaturatedRetirementStillAllowsBackgroundAndCancelsQueuedShutdown()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task running = m_jobs.RunShutdownAsync(() =>
        {
            entered.SetResult();
            Assert.True(release.Wait(m_timeout));
            return Task.CompletedTask;
        });
        try
        {
            await entered.Task.WaitAsync(m_timeout);
            using var cancellation = new CancellationTokenSource();
            Task queued = m_jobs.RunShutdownAsync(() => throw new InvalidOperationException(), cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(m_timeout));
            await m_jobs.RunAsync(() => 1).WaitAsync(m_timeout);
        }
        finally
        {
            release.Set();
            await running.WaitAsync(m_timeout);
        }
    }

    [Fact]
    public void DedicatedClaimsSurviveJoinTimeoutAndReturnOnlyAfterExit()
    {
        using var release = new ManualResetEventSlim();
        List<DedicatedThreadLease> workers = [];
        try
        {
            for (int index = 0; index < m_jobs.dedicatedCapacity; index++)
            {
                workers.Add(m_jobs.StartThread("dedicated", () => Assert.True(release.Wait(m_timeout))));
            }
            Assert.False(workers[0].Join(TimeSpan.Zero));
            Assert.Throws<InvalidOperationException>(() => m_jobs.StartThread("excess", () => {}));
        }
        finally
        {
            release.Set();
            foreach (DedicatedThreadLease worker in workers)
            {
                worker.Dispose();
            }
        }
        using DedicatedThreadLease replacement = m_jobs.StartThread("replacement", () => {});
        Assert.True(replacement.Join(m_timeout));
    }

    [Fact]
    public async Task EntryCancelsQueuedProjectsAndTerminatesStalledChildrenBeforeRegrant()
    {
        using IDisposable entry = m_jobs.EnterEntry();
        Assert.Throws<InvalidOperationException>(() => m_jobs.EnterEntry());
        await using OwnedProcess slow = m_jobs.StartProcess(Stalled(), m_jobs.processCapacity);
        using var cancellation = new CancellationTokenSource();
        Task<OwnedProcess> other = m_jobs.StartProcessAsync(Stalled(), cancellationToken: cancellation.Token);
        Assert.False(other.IsCompleted);
        JobProcessStatistics usage = m_jobs.GetProcessStatistics();
        Assert.Equal(2, usage.processes);
        Assert.Equal(1, usage.pending);
        Assert.Equal(0, usage.unavailable);
        Assert.True(usage.threads > 0);
        Assert.True(usage.residentBytes > 0);
        Assert.True(usage.cpuTime > TimeSpan.Zero);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other.WaitAsync(m_timeout));
        Task<OwnedProcess> pending = m_jobs.StartProcessAsync(Stalled());
        entry.Dispose();
        Assert.True(slow.process.HasExited);
        await slow.exit.WaitAsync(m_timeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(m_timeout));
        Assert.Equal(1, m_jobs.GetProcessStatistics().processes);
        Assert.Equal(0, m_jobs.GetProcessStatistics().pending);
        using IDisposable next = m_jobs.EnterEntry();
        entry.Dispose();
        Assert.Throws<InvalidOperationException>(() => m_jobs.EnterEntry());
        ProcessOutput result = await m_jobs.RunProcessAsync(Shell("exit 0", "exit 0"), m_jobs.processCapacity);
        Assert.Equal(0, result.exitCode);
    }

    [Fact]
    public async Task CancelingWholeGrantWaiterAdmitsTheNextChildWithoutReleasingTheLiveChild()
    {
        if (m_jobs.processCapacity == 1) return;

        await using OwnedProcess live = m_jobs.StartProcess(Stalled());
        using var cancellation = new CancellationTokenSource(m_timeout);
        using var smallCancellation = new CancellationTokenSource(m_timeout);
        Task<OwnedProcess> full = m_jobs.StartProcessAsync(Stalled(), m_jobs.processCapacity, cancellation.Token);
        Task<ProcessOutput> small = m_jobs.RunProcessAsync(Shell("exit 0", "exit 0"), cancellationToken: smallCancellation.Token);
        Assert.False(full.IsCompleted);
        Assert.False(small.IsCompleted);
        InvalidOperationException blocked = Assert.Throws<InvalidOperationException>(() => m_jobs.StartProcess(Stalled()));
        Assert.Contains($"available {m_jobs.processCapacity - 1}", blocked.Message);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => full.WaitAsync(m_timeout));
        Assert.Equal(0, (await small.WaitAsync(m_timeout)).exitCode);
        Assert.False(live.exit.IsCompleted);
    }

    [Fact]
    public async Task RetainedGrantRejectsImpossibleReplacementWithoutStoppingTheHolder()
    {
        var group = new object();
        using IDisposable retention = m_jobs.RetainProcessGroupForAdmission(group);
        await using OwnedProcess live = m_jobs.StartProcess(Stalled(), group, m_jobs.processCapacity);
        using var cancellation = new CancellationTokenSource(m_timeout);
        InvalidOperationException capacity = await Assert.ThrowsAsync<InvalidOperationException>(() => m_jobs.RunIOAsync(
            () => m_jobs.StartToolProcessAsync(Stalled(), allowParallelism: false, cancellation.Token),
            cancellation.Token
        ));
        Assert.Contains("requested 1", capacity.Message);
        Assert.Contains($"capacity {m_jobs.processCapacity}", capacity.Message);
        Assert.Contains($"PID {live.process.Id}, {live.quota} units", capacity.Message);
        Assert.False(live.exit.IsCompleted);
        Assert.Equal(0, m_jobs.GetProcessStatistics().pending);
    }

    [Fact]
    public async Task NestedRoleEnforcesItsLocalGrantOnToolDescendants()
    {
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        string test = nameof(FailedStartsAndPrelaunchCancellationPreserveTheFullGrant);
        var role = new ProcessStartInfo(host);
        role.ArgumentList.Add("vstest");
        role.ArgumentList.Add(typeof(JobResourceManagerTests).Assembly.Location);
        role.ArgumentList.Add("--Tests:" + test);
        role.ArgumentList.Add("--logger:console;verbosity=normal");
        using var timeout = new CancellationTokenSource(m_timeout);
        ProcessOutput result = await m_jobs.RunProcessAsync(role, quota: 1, cancellationToken: timeout.Token);
        Assert.True(result.exitCode == 0, result.error + result.output);
        Assert.Contains(test, result.output);
    }

    [Fact]
    public async Task FailedStartsAndPrelaunchCancellationPreserveTheFullGrant()
    {
        if (Environment.GetEnvironmentVariable("INNO_JOB_QUOTA") is string inherited)
        {
            Assert.InRange(m_jobs.processCapacity, 1, int.Parse(inherited, System.Globalization.CultureInfo.InvariantCulture));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => m_jobs.StartProcess(Stalled(), m_jobs.processCapacity + 1));
        var missing = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m_jobs.RunProcessAsync(
            missing,
            m_jobs.processCapacity,
            new CancellationToken(canceled: true)
        ));
        await Assert.ThrowsAsync<Win32Exception>(() => m_jobs.RunProcessAsync(missing, m_jobs.processCapacity));
        ProcessOutput result = await m_jobs.RunProcessAsync(
            Shell("echo $INNO_JOB_QUOTA:$DOTNET_PROCESSOR_COUNT", "echo %INNO_JOB_QUOTA%:%DOTNET_PROCESSOR_COUNT%"),
            m_jobs.processCapacity
        ).WaitAsync(m_timeout);
        Assert.Equal($"{m_jobs.processCapacity}:{m_jobs.processCapacity}", result.output.Trim());
    }

    [Fact]
    public async Task CancellationAfterLaunchReclaimsCapacityBeforeCompetingProjectStarts()
    {
        using var cancellation = new CancellationTokenSource();
        await using OwnedProcess first = m_jobs.StartProcess(Stalled(), m_jobs.processCapacity, cancellation.Token);
        Task<OwnedProcess> second = m_jobs.StartProcessAsync(Stalled(), m_jobs.processCapacity);
        Assert.False(second.IsCompleted);
        cancellation.Cancel();
        await using OwnedProcess replacement = await second.WaitAsync(m_timeout);
        Assert.True(first.process.HasExited);
        Assert.Equal(m_jobs.processCapacity, replacement.quota);
        await first.exit.WaitAsync(m_timeout);
    }

    [Fact]
    public async Task IndependentHandoffSurvivesParentShutdownAndRejectsCanceledOrExitedEntries()
    {
        using IDisposable entry = m_jobs.EnterEntry();
        using var cancellation = new CancellationTokenSource();
        await using (OwnedProcess canceled = m_jobs.StartEntry(Stalled(), cancellation.Token))
        {
            cancellation.Cancel();
            await canceled.exit.WaitAsync(m_timeout);
            Assert.Throws<InvalidOperationException>(canceled.TransferToIndependentEntry);
        }
        await using (OwnedProcess exited = m_jobs.StartEntry(Shell("exit 0", "exit 0")))
        {
            await exited.exit.WaitAsync(m_timeout);
            Assert.Throws<InvalidOperationException>(exited.TransferToIndependentEntry);
        }
        await using OwnedProcess independent = m_jobs.StartEntry(Stalled());
        StreamWriter input = independent.process.StandardInput;
        try
        {
            independent.TransferToIndependentEntry();
            Assert.Equal(1, m_jobs.GetProcessStatistics().processes);
            await using OwnedProcess worker = m_jobs.StartProcess(Stalled(), m_jobs.processCapacity);
            entry.Dispose();
            await worker.exit.WaitAsync(m_timeout);
            Assert.False(independent.exit.IsCompleted);
        }
        finally
        {
            input.Close();
        }
        await independent.exit.WaitAsync(m_timeout);
    }

    [Fact]
    public async Task BothPipesDrainBeyondKernelCapacityAndPreserveNonzeroExit()
    {
        ProcessStartInfo start = Shell(
            "i=0; while [ $i -lt 9000 ]; do echo stdout0123456789; echo stderr0123456789 >&2; i=$((i+1)); done; exit 7",
            "(for /L %i in (1,1,9000) do @(echo stdout0123456789& echo stderr0123456789 1>&2)) & exit 7"
        );
        ProcessOutput output = await m_jobs.RunProcessAsync(start).WaitAsync(m_timeout);
        Assert.Equal(7, output.exitCode);
        Assert.Equal(9000, output.output.Count(value => value == '\n'));
        Assert.Equal(9000, output.error.Count(value => value == '\n'));
    }

    [Fact]
    public async Task OversizedPipeFailsAndReleasesTheGrant()
    {
        ProcessStartInfo start = Shell(
            "head -c 9000000 /dev/zero >&2",
            "for /L %i in (1,1,100000) do @echo " + new string('x', 100) + " 1>&2"
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => m_jobs.RunProcessAsync(start).WaitAsync(m_timeout));
        await using OwnedProcess replacement = m_jobs.StartProcess(Stalled(), m_jobs.processCapacity);
    }

    private ProcessStartInfo Stalled()
    {
        ProcessStartInfo start = Shell("read line", "set /p line=");
        start.RedirectStandardInput = true;
        return start;
    }

    private ProcessStartInfo Shell(
        string unix,
        string windows
    ) {
        if (OperatingSystem.IsWindows())
        {
            return new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", windows } };
        }

        return new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", unix } };
    }
}
