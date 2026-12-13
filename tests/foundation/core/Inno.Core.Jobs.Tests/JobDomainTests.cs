using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;
using Inno.Core.Execution;

namespace Inno.Core.Jobs.Tests;

[Collection(nameof(JobDomainTests))]
public sealed class JobDomainTests
{
    [Theory]
    [InlineData(JobExecutionMode.SingleThread)]
    [InlineData(JobExecutionMode.WorkerPool)]
    public void RejectsCollidingSlotsAndStaleFramesBeforeAdmissionOrHelping(JobExecutionMode mode)
    {
        var options = new JobSchedulerOptions { workerCount = 1, maxFrameJobs = 3 };
        using var first = new JobScheduler(mode, options);
        using var second = new JobScheduler(mode, options);
        first.BeginFrame();
        JobHandle stale = first.Schedule(() => {});
        first.EndFrame();
        second.BeginFrame();
        second.Schedule(() => {});
        second.EndFrame();

        first.BeginFrame();
        second.BeginFrame();
        JobHandle foreign = second.Schedule(() => {});
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        if (mode == JobExecutionMode.WorkerPool)
        {
            first.Schedule(() =>
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        }
        else
        {
            first.Schedule(() => {});
        }
        int calls = 0;
        try
        {
            JobHandle local = first.Schedule(() => calls++);
            Assert.False(default(JobHandle).isValid);
            Assert.True(local.isValid);
            Assert.Throws<ArgumentException>(() => first.Schedule(_ => calls++, null, [local, default]));
            Assert.Throws<ArgumentException>(() => first.CombineDependencies([local, default]));
            Assert.Throws<ArgumentException>(() => first.CompleteAll([local, default]));
            Assert.Throws<ArgumentException>(() => first.Complete(default));
            foreach (JobHandle invalid in new[] { foreign, stale })
            {
                Assert.Throws<InvalidOperationException>(() => first.Schedule(_ => calls++, null, [local, invalid]));
                Assert.Throws<InvalidOperationException>(() => first.CombineDependencies([local, invalid]));
                Assert.Throws<InvalidOperationException>(() => first.CompleteAll([local, invalid]));
                Assert.Throws<InvalidOperationException>(() => first.Complete(invalid));
            }
            Assert.Equal(0, calls);
            Assert.Equal(2, first.statistics.frameJobs);
            first.Schedule(_ => calls++, null, [local]);
            Assert.Equal(3, first.statistics.frameJobs);
            Assert.Throws<InvalidOperationException>(() => first.Schedule(() => {}));
        }
        finally
        {
            release.Set();
        }
        first.EndFrame();
        second.EndFrame();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void HelpingDoesNotRereadMutableCompletionArguments()
    {
        using var jobs = new JobScheduler(JobExecutionMode.SingleThread);
        jobs.BeginFrame();
        var handles = new JobHandle[2];
        bool completed = false;
        handles[0] = jobs.Schedule(() => handles[1] = default);
        handles[1] = jobs.Schedule(() => completed = true);
        jobs.CompleteAll(handles);
        Assert.True(completed);
        jobs.EndFrame();
    }

    [Theory]
    [InlineData(JobExecutionMode.SingleThread)]
    [InlineData(JobExecutionMode.WorkerPool)]
    public void HelpersAndQueuedCallbacksRestoreTheirCallerAfterCancellationAndRevocation(JobExecutionMode mode)
    {
        var slot = new ExecutionSlot<string>("session");
        using IDisposable creator = slot.Enter("A");
        using var jobs = new JobScheduler(mode, new JobSchedulerOptions { workerCount = 1 });
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        jobs.BeginFrame();
        if (mode == JobExecutionMode.WorkerPool)
        {
            jobs.Schedule(() =>
            {
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        }

        try
        {
            using IDisposable submitter = slot.Enter("B");
            int owner = Environment.CurrentManagedThreadId;
            JobHandle parent = jobs.Schedule(() =>
            {
                Assert.Equal(owner, Environment.CurrentManagedThreadId);
                Assert.Equal("B", slot.current);
                using IDisposable nested = slot.Enter("nested");
                JobHandle child = jobs.Schedule(() =>
                {
                    Assert.Equal("nested", slot.current);
                    throw new OperationCanceledException();
                });
                using IDisposable waiter = slot.Enter("waiter");
                InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => jobs.Complete(child));
                Assert.IsType<OperationCanceledException>(failure.InnerException);
                Assert.Equal("waiter", slot.current);
            });
            jobs.EnqueueMainThread(() => Assert.Equal("B", slot.current));

            using IDisposable caller = slot.Enter("C");
            jobs.Complete(parent);
            Assert.Equal("C", slot.current);
            jobs.DrainMainThreadQueue();
            Assert.Equal("C", slot.current);
            JobHandle revoked;
            using (slot.Enter("revoked"))
            {
                revoked = jobs.Schedule(() => Assert.False(slot.TryGet(out _)));
                jobs.EnqueueMainThread(() => Assert.False(slot.TryGet(out _)));
            }
            jobs.Complete(revoked);
            jobs.DrainMainThreadQueue();
            Assert.Equal("C", slot.current);
        }
        finally
        {
            release.Set();
        }
        AggregateException failures = Assert.Throws<AggregateException>(jobs.EndFrame);
        Assert.IsType<OperationCanceledException>(Assert.Single(failures.InnerExceptions).InnerException);
        Assert.Equal("A", slot.current);
    }

    [Fact]
    public void PhysicalWorkersStealOnlyLiveAuthorizedBindingsAndDiscardAmbientWrites()
    {
        var ambient = new AsyncLocal<string?> { Value = "creator" };
        var slot = new ExecutionSlot<string>("session");
        var owner = new ExecutionSlot<string>("owner");
        using IDisposable creator = slot.Enter("A");
        using var jobs = new JobScheduler(JobExecutionMode.WorkerPool, new JobSchedulerOptions { workerCount = 2 });
        using IDisposable submitter = slot.Enter("B");
        using IDisposable affinity = owner.Enter("owner", threadAffine: true);
        ambient.Value = "submitter";
        using var submitted = new ManualResetEventSlim();
        using var stolen = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        jobs.BeginFrame();
        JobHandle parent = jobs.Schedule(() =>
        {
            try
            {
                Assert.Equal("B", slot.current);
                Assert.Null(ambient.Value);
                Assert.False(owner.TryGet(out _));
                int producer = Environment.CurrentManagedThreadId;
                using IDisposable nested = slot.Enter("nested");
                ambient.Value = "producer";
                jobs.Schedule(() =>
                {
                    try
                    {
                        Assert.NotEqual(producer, Environment.CurrentManagedThreadId);
                        Assert.Equal("nested", slot.current);
                        Assert.Null(ambient.Value);
                        ambient.Value = "thief";
                        throw new FormatException("child");
                    }
                    finally
                    {
                        stolen.Set();
                    }
                });
                submitted.Set();
                Assert.True(stolen.Wait(TimeSpan.FromSeconds(10)));
                Assert.Equal("producer", ambient.Value);
                Assert.Equal("nested", slot.current);
            }
            finally
            {
                finished.Set();
            }
        });
        if (JobResourceManager.instance.computeCapacity == 1)
        {
            // A single admitted worker must keep its binding alive while the owner steals the child.
            Assert.True(submitted.Wait(TimeSpan.FromSeconds(10)));
            jobs.Complete(parent);
        }
        Assert.True(finished.Wait(TimeSpan.FromSeconds(10)));
        jobs.Complete(parent);
        AggregateException failures = Assert.Throws<AggregateException>(jobs.EndFrame);
        Assert.IsType<FormatException>(Assert.Single(failures.InnerExceptions).InnerException);
        Assert.Equal("submitter", ambient.Value);
        Assert.Equal("B", slot.current);

        jobs.BeginFrame();
        JobHandle next = jobs.Schedule(() =>
        {
            Assert.Null(ambient.Value);
            Assert.Equal("B", slot.current);
        });
        jobs.Complete(next);
        jobs.EndFrame();
    }

    [Fact]
    public void FailedWorkerCannotLeakAmbientStateIntoPeerWithRevokedSubmission()
    {
        var slot = new ExecutionSlot<string>("session");
        var ambient = new AsyncLocal<string?>();
        var options = new JobSchedulerOptions { workerCount = 1 };
        using IDisposable creator = slot.Enter("A");
        using var first = new JobScheduler(JobExecutionMode.WorkerPool, options);
        using var second = new JobScheduler(JobExecutionMode.WorkerPool, options);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        first.BeginFrame();
        second.BeginFrame();
        Thread? worker = null;
        using IDisposable submitter = slot.Enter("B");
        first.Schedule(() =>
        {
            worker = Thread.CurrentThread;
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal("B", slot.current);
            ambient.Value = "failed worker";
            throw new FormatException("first");
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            using (slot.Enter("retired"))
            {
                second.Schedule(() =>
                {
                    Assert.Same(worker, Thread.CurrentThread);
                    Assert.False(slot.TryGet(out _));
                    Assert.Null(ambient.Value);
                    completed.Set();
                });
            }
        }
        finally
        {
            release.Set();
        }
        Assert.True(completed.Wait(TimeSpan.FromSeconds(10)));
        AggregateException failures = Assert.Throws<AggregateException>(first.EndFrame);
        Assert.IsType<FormatException>(Assert.Single(failures.InnerExceptions).InnerException);
        first.Dispose();
        second.EndFrame();
        Assert.Equal("B", slot.current);
        Assert.Null(ambient.Value);
    }

    [Fact]
    public void InlineBatchesBorrowSubmissionScopeAndPreserveFrameFailures()
    {
        var slot = new ExecutionSlot<string>("session");
        using IDisposable creator = slot.Enter("A");
        using var jobs = new JobScheduler(JobExecutionMode.WorkerPool, new JobSchedulerOptions
        {
            workerCount = 1,
            inlineBatchThreshold = 1,
            maxFrameJobs = 2
        });
        jobs.BeginFrame();
        int owner = Environment.CurrentManagedThreadId;
        using IDisposable submitter = slot.Enter("B");
        bool called = false;
        Assert.Throws<InvalidOperationException>(() => jobs.ParallelFor(2, 1, (
            _,
            _
        ) => called = true));
        Assert.False(called);
        JobHandle barrier = jobs.ParallelFor(1, 1, (
            _,
            _
        ) =>
        {
            Assert.Equal(owner, Environment.CurrentManagedThreadId);
            Assert.Equal("B", slot.current);
            using IDisposable inner = slot.Enter("nested");
            called = true;
            throw new OperationCanceledException();
        });
        Assert.True(called);
        Assert.Equal("B", slot.current);
        jobs.Complete(barrier);
        AggregateException failures = Assert.Throws<AggregateException>(jobs.EndFrame);
        Assert.IsType<OperationCanceledException>(Assert.Single(failures.InnerExceptions).InnerException);
        Assert.Equal("B", slot.current);
    }

    [Fact]
    public void EightPreviewDomainsRotateOneSharedWorkerUntilLastRetirement()
    {
        List<JobScheduler> previews = [];
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var drained = new CountdownEvent(16);
        using var continued = new ManualResetEventSlim();
        List<int> order = [];
        Thread? worker = null;
        try
        {
            for (int index = 0; index < 8; index++)
            {
                var jobs = new JobScheduler(JobExecutionMode.WorkerPool, new JobSchedulerOptions { workerCount = 1 });
                previews.Add(jobs);
                jobs.BeginFrame();
            }
            previews[0].Schedule(() =>
            {
                worker = Thread.CurrentThread;
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            for (int index = 0; index < previews.Count; index++)
            {
                int domain = index;
                previews[index].Schedule(Visit);
                previews[index].Schedule(Visit);

                void Visit()
                {
                    Assert.Same(worker, Thread.CurrentThread);
                    order.Add(domain);
                    drained.Signal();
                }
            }
            release.Set();
            Assert.True(drained.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 0, 1, 2, 3, 4, 5, 6, 7], order);
            previews[0].Dispose();
            Assert.Throws<ObjectDisposedException>(() => previews[0].BeginFrame());
            previews[7].Schedule(() =>
            {
                Assert.Same(worker, Thread.CurrentThread);
                continued.Set();
            });
            Assert.True(continued.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(worker!.IsAlive);
        }
        finally
        {
            release.Set();
            foreach (JobScheduler jobs in previews)
            {
                jobs.Dispose();
            }
        }
        Assert.False(worker!.IsAlive);
    }
}
