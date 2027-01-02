using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using Xunit;
using Inno.Build.TaskHosting;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Integration.Tests;

public sealed class BindingMaterializationTests : IDisposable
{
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoBindingConsumption", Guid.NewGuid().ToString("N"));
    private readonly RecordingBuildEngine m_engine = new();

    public BindingMaterializationTests()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "fixture", "fixture-target", "selected", "Generated"));
        Directory.CreateDirectory(Path.Combine(m_root, "fixture", "fixture-target", "selected", "Native"));
        File.WriteAllText(
            Path.Combine(m_root, "fixture", "fixture-target", "selected", "Generated", "Bindings.cs"),
            "public static class Binding { }"
        );
        m_buildArtifactManifest.Write(Path.Combine(m_root, "fixture", "fixture-target", "selected"), "selected", ["Native", "Generated"]);
    }

    public void Dispose() => Directory.Delete(m_root, recursive: true);

    [Fact]
    public async Task ConsumerCopySurvivesSourceRetirementAndUnchangedCopyKeepsTimestamp()
    {
        MaterializeBindingsTask first = CreateTask();
        Assert.True(first.Execute());
        string contents = File.ReadAllText(first.MaterializedSource);
        DateTime timestamp = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(first.MaterializedSource, timestamp);
        timestamp = File.GetLastWriteTimeUtc(first.MaterializedSource);
        MaterializeBindingsTask second = CreateTask();
        Assert.True(second.Execute());
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(second.MaterializedSource));
        using (BuildArtifactWriteLease retirement = await BuildArtifactWriteLease.AcquireAsync(first.ArtifactDirectory, m_root))
        {
            Directory.Delete(first.ArtifactDirectory, recursive: true);
        }
        Assert.Equal(contents, File.ReadAllText(first.MaterializedSource));
    }

    [Fact]
    public void DamagedArtifactDoesNotReplaceAnExistingConsumerCopy()
    {
        MaterializeBindingsTask first = CreateTask();
        Assert.True(first.Execute());
        string original = File.ReadAllText(first.MaterializedSource);
        File.WriteAllText(first.Source, "invalid");
        MaterializeBindingsTask damaged = CreateTask();
        Assert.False(damaged.Execute());
        Assert.Empty(damaged.MaterializedSource);
        Assert.Equal(original, File.ReadAllText(first.MaterializedSource));
        Assert.NotEmpty(m_engine.errors);
    }

    [Fact]
    public void ForeignTargetCannotConsumeAValidArtifact()
    {
        MaterializeBindingsTask task = CreateTask();
        task.TargetID = "another-target";
        Assert.False(task.Execute());
        Assert.False(Directory.Exists(task.IntermediateDirectory));
        Assert.Contains(m_engine.errors, error => error.Message!.Contains("another-target", StringComparison.Ordinal));
    }

    [Fact]
    public void RelativeArtifactOwnerIsRejectedBeforeCreatingAConsumerDirectory()
    {
        MaterializeBindingsTask task = CreateTask();
        task.ArtifactDirectory = "relative-owner";
        Assert.False(task.Execute());
        Assert.False(Directory.Exists(task.IntermediateDirectory));
    }

    [Fact]
    public async Task CancellationDoesNotDisturbAnExclusivePublisher()
    {
        MaterializeBindingsTask task = CreateTask();
        using BuildArtifactWriteLease publisher = await BuildArtifactWriteLease.AcquireAsync(task.ArtifactDirectory, m_root);
        Task<bool> waiting = Task.Run(task.Execute);
        task.Cancel();
        Assert.False(await waiting);
        Assert.False(Directory.Exists(task.IntermediateDirectory));
        Assert.True(BuildArtifactManifest.IsComplete(task.ArtifactDirectory, task.Fingerprint, ["Native", "Generated"]));
    }

    [Fact]
    public async Task SourceConsumerYieldsItsNodeAndWaitsForThePublicationOwner()
    {
        MaterializeBindingsTask task = CreateSourceTask();
        using FileLease publisher = await FileLease.AcquireAsync(sourcePublicationLock, TimeSpan.FromSeconds(5));
        Task<bool> waiting = Task.Run(task.Execute);
        try
        {
            await m_engine.yielded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(m_engine.reacquired);
            Assert.False(waiting.IsCompleted);
            Assert.False(Directory.Exists(task.IntermediateDirectory));
            File.WriteAllText(task.Source, "public static class PublishedBinding { }");
            new BindingFixture().WriteReceipt(m_root, task.ComponentProject, task.TargetID);
        }
        finally
        {
            publisher.Dispose();
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(m_engine.reacquired);
        Assert.Equal(File.ReadAllText(task.Source), File.ReadAllText(task.MaterializedSource));
        Assert.Empty(m_engine.errors);
    }

    [Fact]
    public async Task CancelingASourceConsumerRetainsThePublisherAndPreviousConsumerCopy()
    {
        MaterializeBindingsTask task = CreateSourceTask();
        Directory.CreateDirectory(Path.Combine(task.IntermediateDirectory, "bindings"));
        string previous = Path.Combine(task.IntermediateDirectory, "bindings", "Bindings.cs");
        File.WriteAllText(previous, "previous");
        using FileLease publisher = await FileLease.AcquireAsync(sourcePublicationLock, TimeSpan.FromSeconds(5));
        Task<bool> waiting = Task.Run(task.Execute);
        await m_engine.yielded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        task.Cancel();
        Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(m_engine.reacquired);
        Assert.Empty(task.MaterializedSource);
        Assert.Equal("previous", File.ReadAllText(previous));
        Assert.Equal("public static class HostBinding { }", File.ReadAllText(task.Source));
        await Assert.ThrowsAsync<TimeoutException>(async () =>
        {
            using FileLease conflicting = await FileLease.AcquireAsync(sourcePublicationLock, TimeSpan.FromMilliseconds(100));
        });
    }

    private string sourcePublicationLock => Path.Combine(m_root, "artifacts", "build-tools", "bindings", "publication.lock");

    private MaterializeBindingsTask CreateSourceTask()
    {
        MaterializeBindingsTask task = CreateTask();
        task.ArtifactDirectory = string.Empty;
        task.Source = Path.Combine(m_root, "component", "Generated", "fixture-target", "Managed", "Bindings.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(task.Source)!);
        File.WriteAllText(task.Source, "public static class HostBinding { }");
        return task;
    }

    private MaterializeBindingsTask CreateTask()
        => new()
    {
        EngineRoot = m_root,
        TargetID = "fixture-target",
        ComponentID = "fixture",
        Source = Path.Combine(m_root, "fixture", "fixture-target", "selected", "Generated", "Bindings.cs"),
        ArtifactDirectory = Path.Combine(m_root, "fixture", "fixture-target", "selected"),
        ArtifactOwnerDirectory = m_root,
        Fingerprint = "selected",
        ComponentProject = Path.Combine(m_root, "component", "Component.csproj"),
        IntermediateDirectory = Path.Combine(m_root, "sdk", "obj"),
        BuildEngine = m_engine
    };

    private sealed class RecordingBuildEngine : IBuildEngine3
    {
        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => string.Empty;
        public bool IsRunningMultipleNodes => true;

        public void Yield() => yielded.TrySetResult();

        public void Reacquire()
        {
            if (failReacquire)
            {
                throw new InvalidOperationException("The build node is unavailable.");
            }
            reacquired = true;
        }

        public void LogErrorEvent(BuildErrorEventArgs error) => errors.Add(error);

        public void LogWarningEvent(BuildWarningEventArgs warning) {}

        public void LogMessageEvent(BuildMessageEventArgs message) {}

        public void LogCustomEvent(CustomBuildEventArgs custom) {}

        public bool BuildProjectFile(
            string project,
            string[] targets,
            IDictionary properties,
            IDictionary outputs
        ) => throw new NotSupportedException();

        public bool BuildProjectFile(
            string project,
            string[] targets,
            IDictionary properties,
            IDictionary outputs,
            string toolsVersion
        ) => throw new NotSupportedException();

        public BuildEngineResult BuildProjectFilesInParallel(
            string[] projects,
            string[] targets,
            IDictionary[] properties,
            IList<string>[] removedProperties,
            string[] toolsVersions,
            bool returnTargetOutputs
        ) => throw new NotSupportedException();

        public bool BuildProjectFilesInParallel(
            string[] projects,
            string[] targets,
            IDictionary[] properties,
            IDictionary[] outputs,
            string[] toolsVersions,
            bool useResultsCache,
            bool unloadProjects
        ) => throw new NotSupportedException();

        internal List<BuildErrorEventArgs> errors { get; } = [];
        internal TaskCompletionSource yielded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool reacquired { get; private set; }
        internal bool failReacquire { get; set; }
    }
}
