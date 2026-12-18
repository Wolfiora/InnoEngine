using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xunit;
using Inno.Build.TaskHosting;
using Inno.Build.Toolchains;
using Inno.Core.IO;

using AsyncTask = System.Threading.Tasks.Task;

namespace Inno.Build.Integration.Tests;

public sealed class TaskHostPublicationTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoTaskPublication", Guid.NewGuid().ToString("N"));
    private readonly RecordingBuildEngine m_engine = new();

    public TaskHostPublicationTests()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "input"));
        File.WriteAllBytes(Path.Combine(m_root, "input", "Inno.Build.Tasks.dll"), [1, 2, 3, 4]);
    }

    public void Dispose() => Directory.Delete(m_root, recursive: true);

    [Fact]
    public void RepeatedPublicationReusesOneVerifiedRuntimeWithoutChangingItsFiles()
    {
        PublishTaskHostTask first = CreateTask();
        Assert.True(first.Execute());
        DateTime timestamp = File.GetLastWriteTimeUtc(first.PublishedAssembly);
        PublishTaskHostTask second = CreateTask();
        Assert.True(second.Execute());
        Assert.Equal(first.PublishedAssembly, second.PublishedAssembly);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(second.PublishedAssembly));
        Assert.Single(Directory.GetDirectories(Path.Combine(m_root, "hosts")));
        Assert.Empty(m_engine.errors);
    }

    [Fact]
    public async AsyncTask ConcurrentReadersShareTheCompleteContentIdentity()
    {
        PublishTaskHostTask first = CreateTask();
        PublishTaskHostTask second = CreateTask();
        bool[] results = await AsyncTask.WhenAll(AsyncTask.Run(first.Execute), AsyncTask.Run(second.Execute));
        Assert.All(results, result => Assert.True(result));
        Assert.Equal(first.PublishedAssembly, second.PublishedAssembly);
        Assert.Single(Directory.GetDirectories(Path.Combine(m_root, "hosts")));
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(m_root, "loads")).Length);
    }

    [Fact]
    public void ChangedSelectedSourceCannotPublishOrReplaceAnExistingRuntime()
    {
        PublishTaskHostTask first = CreateTask();
        Assert.True(first.Execute());
        PublishTaskHostTask frozen = CreateTask();
        File.WriteAllBytes(Path.Combine(m_root, "input", "Inno.Build.Tasks.dll"), [4, 3, 2, 1]);
        Assert.False(frozen.Execute());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(first.PublishedAssembly));
        Assert.Single(m_engine.errors);
    }

    [Fact]
    public void CacheValidationDetectsSameLengthAndTimestampTamperingAndExtraPayload()
    {
        PublishTaskHostTask first = CreateTask();
        Assert.True(first.Execute());
        DateTime timestamp = File.GetLastWriteTimeUtc(first.PublishedAssembly);
        File.WriteAllBytes(first.PublishedAssembly, [4, 3, 2, 1]);
        File.SetLastWriteTimeUtc(first.PublishedAssembly, timestamp);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(first.PublishedAssembly)!, "unselected.dll"), "extra");
        PublishTaskHostTask repaired = CreateTask();
        Assert.True(repaired.Execute());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(repaired.PublishedAssembly));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(repaired.PublishedAssembly)!));
    }

    [Fact]
    public void CanceledBootstrapNeverCreatesACacheOrReader()
    {
        PublishTaskHostTask task = CreateTask();
        task.Cancel();
        Assert.False(task.Execute());
        Assert.False(Directory.Exists(Path.Combine(m_root, "hosts")));
        Assert.False(Directory.Exists(Path.Combine(m_root, "loads")));
    }

    [Fact]
    public async AsyncTask RetirementKeepsLiveReadersAndReleasesDeadReadersAndTheirUnreferencedRuntime()
    {
        TaskHostPublicationProcess old = await TaskHostPublicationProcess.StartAsync(m_root);
        await using TaskHostPublicationProcess live = await TaskHostPublicationProcess.StartAsync(m_root);
        try
        {
            string oldRuntime = old.publishedAssembly;
            Assert.Equal(oldRuntime, live.publishedAssembly);
            await old.DisposeAsync();
            File.WriteAllBytes(Path.Combine(m_root, "input", "Inno.Build.Tasks.dll"), [5, 6, 7, 8]);
            Assert.True(CreateTask().Execute());
            Assert.True(Directory.Exists(Path.GetDirectoryName(old.loadDirectory)!));
            var loads = new BuildCachePublisher(Path.Combine(m_root, "loads"), BuildCacheArtifactRole.ProcessWorkingDirectory);
            string previous = Path.GetDirectoryName(old.loadDirectory)!;
            using (await FileLease.AcquireSharedAsync(previous + ".lock", TimeSpan.Zero))
            {
                loads.RetireExitedLoaders();
                Assert.True(Directory.Exists(previous));
            }
            Assert.True(Directory.Exists(live.loadDirectory));
            Assert.True(File.Exists(oldRuntime));
            await MaintainAsync();
            Assert.False(Directory.Exists(Path.GetDirectoryName(old.loadDirectory)!));
            Assert.True(File.Exists(oldRuntime));
            await live.DisposeAsync();
            await MaintainAsync();
            Assert.False(File.Exists(oldRuntime));
        }
        finally
        {
            await old.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("../escaped.dll")]
    [InlineData("C:/escaped.dll")]
    public void InvalidInputIdentityFailsBeforeCreatingOutput(string relative)
    {
        PublishTaskHostTask task = CreateTask();
        task.InputFiles[0].SetMetadata("RelativePath", relative);
        Assert.False(task.Execute());
        Assert.False(Directory.Exists(Path.Combine(m_root, "hosts")));
    }

    [Fact]
    public async AsyncTask BootstrapRetirementPreservesCurrentProcessAndRemovesOnlyConfirmedDeadOwners()
    {
        await using TaskHostPublicationProcess previous = await TaskHostPublicationProcess.StartAsync(m_root);
        await previous.DisposeAsync();
        PublishTaskHostTask current = CreateTask();
        current.PublisherDirectory = Path.Combine(m_root, "publishers", Guid.NewGuid().ToString("N"), "Debug");
        Directory.CreateDirectory(current.PublisherDirectory);
        Assert.True(current.Execute());
        Assert.True(Directory.Exists(Path.GetDirectoryName(previous.publisherDirectory)!));
        await MaintainAsync();
        Assert.False(Directory.Exists(Path.GetDirectoryName(previous.publisherDirectory)!));
        Assert.True(Directory.Exists(current.PublisherDirectory));
    }

    private PublishTaskHostTask CreateTask()
    {
        string source = Path.Combine(m_root, "input", "Inno.Build.Tasks.dll");
        var file = new TaskItem(source);
        file.SetMetadata("RelativePath", "Inno.Build.Tasks.dll");
        file.SetMetadata("FileHash", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));
        return new PublishTaskHostTask
        {
            InputFiles = [file],
            CacheDirectory = Path.Combine(m_root, "hosts"),
            LoadDirectory = Path.Combine(m_root, "loads", Guid.NewGuid().ToString("N"), "Debug"),
            BuildEngine = m_engine
        };
    }

    private async AsyncTask MaintainAsync()
    {
        BuildCacheOwnerDescriptor[] owners =
        [
            new BuildCachePublisher(Path.Combine(m_root, "hosts"), BuildCacheArtifactRole.ImmutableArtifact).Describe("hosts"),
            new BuildCachePublisher(Path.Combine(m_root, "loads"), BuildCacheArtifactRole.ProcessWorkingDirectory).Describe("loads"),
            new BuildCachePublisher(
                Path.Combine(m_root, "publishers"),
                BuildCacheArtifactRole.ProcessWorkingDirectory
            ).Describe("publishers")
        ];
        BuildCacheCleanupResult result = await BuildCacheCleanupPlan.Create(
            m_root,
            owners,
            new BuildCachePolicy(0, 0, TimeSpan.FromSeconds(20)),
            retireAll: true
        ).ExecuteAsync();
        Assert.Empty(result.failures);
    }

    private sealed class RecordingBuildEngine : IBuildEngine
    {
        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => string.Empty;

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

        internal ConcurrentBag<BuildErrorEventArgs> errors { get; } = [];
    }
}
