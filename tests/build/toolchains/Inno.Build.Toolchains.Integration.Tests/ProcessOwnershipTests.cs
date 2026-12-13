using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Toolchains.Integration.Tests;

public sealed class ProcessOwnershipTests
{
    private readonly BuildCacheCleanupPlan.Planner m_buildCacheCleanupPlanPlanner = new();

    private readonly ProcessDirectoryStore m_directories = new();
    private readonly FileLeaseSource m_leases = new();

    [Theory]
    [InlineData("{\"directory\":\"valid\",\"processId\":\"wrong\",\"startedUtcTicks\":1}")]
    [InlineData("{\"directory\":\"valid\",\"processId\":1,\"startedUtcTicks\":null}")]
    public async Task MalformedSubprocessClaimsPreventRetirement(string malformed)
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoMalformedClaim", Guid.NewGuid().ToString("N"));
        try
        {
            using ProcessOwnedDirectory working = await m_directories.CreateAsync(root);
            string record = Assert.Single(Directory.EnumerateFiles(root, "*.work.json"));
            File.WriteAllText(record + ".fixture.process", malformed);
            Assert.NotEqual(ProcessOwnerState.Exited, Assert.Single(m_directories.ReadClaims(root)).ownerState);
            Assert.Throws<IOException>(working.Dispose);
            Assert.True(Directory.Exists(working.directory));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RegistrationAndRetirementCoordinateThroughTheSamePersistentLease()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoClaimHandoff", Guid.NewGuid().ToString("N"));
        try
        {
            using ProcessOwnedDirectory working = await m_directories.CreateAsync(root);
            string path = working.directory;
            string leasePath = Assert.Single(m_directories.ReadClaims(root)).leasePath;
            using FileLease registration = await m_leases.AcquireSharedAsync(leasePath, TimeSpan.FromSeconds(5));
            Task retiring = Task.Run(working.Dispose);
            await Task.Delay(100);
            Assert.False(retiring.IsCompleted);
            Assert.True(Directory.Exists(path));
            m_directories.RegisterCurrentProcess(root, path);
            registration.Dispose();
            await retiring;
            Assert.False(Directory.Exists(path));
            Assert.Empty(m_directories.ReadClaims(root));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ProcessParticipantsReuseOnlyTheSameActiveDeclaredOperation()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoProcessClaim", Guid.NewGuid().ToString("N"));
        try
        {
            string identity = Guid.NewGuid().ToString("N");
            string first = await m_directories.CreateForProcessAsync(root, identity);
            File.WriteAllText(Path.Combine(first, "payload"), "retain");
            Assert.Equal(first, await m_directories.CreateForProcessAsync(root, identity));
            Assert.Equal("retain", File.ReadAllText(Path.Combine(first, "payload")));
            Assert.Single(m_directories.ReadClaims(root));
            string unknown = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.Combine(root, unknown));
            await Assert.ThrowsAsync<InvalidDataException>(() => m_directories.CreateForProcessAsync(root, unknown).AsTask());

            string second = await m_directories.CreateForProcessAsync(root, Guid.NewGuid().ToString("N"));
            await m_directories.RetireForCurrentProcessAsync(first);
            Assert.False(Directory.Exists(first));
            Assert.True(Directory.Exists(second));
            Assert.True(Directory.Exists(Path.Combine(root, unknown)));
            Assert.Single(Directory.EnumerateFiles(root, "*.work.json"));
            await m_directories.RetireForCurrentProcessAsync(second);
            Assert.Empty(m_directories.ReadClaims(root));
            Assert.Empty(Directory.EnumerateFiles(root, "*.work.json"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ProcessIdentityIncludesItsStartTimeAndInvalidIdentityIsConservative()
    {
        var current = new ProcessOwnerStamp();
        Assert.Equal(ProcessOwnerState.Active, current.Query());
        Assert.Equal(ProcessOwnerState.Exited, new ProcessOwnerStamp(current.processId, current.startedUtcTicks - 1).Query());
        Assert.Equal(ProcessOwnerState.Unknown, default(ProcessOwnerStamp).Query());
    }

    [Fact]
    public async Task WorkingClaimPrecedesPayloadAndNeverAdoptsUnrecordedDirectories()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoClaimTests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string unowned = Path.Combine(root, "unowned");
            Directory.CreateDirectory(unowned);
            using ProcessOwnedDirectory working = await m_directories.CreateAsync(root);
            ProcessOwnedDirectoryDescriptor claim = Assert.Single(m_directories.ReadClaims(root));
            Assert.Equal(working.directory, claim.directory);
            Assert.Equal(ProcessOwnerState.Active, claim.ownerState);
            Assert.True(File.Exists(claim.leasePath));
            await Assert.ThrowsAsync<TimeoutException>(() => m_leases.AcquireAsync(claim.leasePath, TimeSpan.Zero).AsTask());
            File.WriteAllText(Path.Combine(working.directory, "payload"), "owned");
            working.Dispose();
            Assert.False(Directory.Exists(working.directory));
            Assert.Empty(m_directories.ReadClaims(root));
            Assert.True(Directory.Exists(unowned));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WorkspacePreferenceDoesNotPermanentlyPinAnIdleWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoWorkspaceRole", Guid.NewGuid().ToString("N"));
        try
        {
            string cache = Path.Combine(root, "cache");
            string workspace = Path.Combine(cache, "workspace");
            Directory.CreateDirectory(workspace);
            File.WriteAllText(Path.Combine(workspace, "payload"), "owned");
            var publisher = new BuildCachePublisher(cache, BuildCacheArtifactRole.ReusableWorkspace);
            using (await publisher.AcquireUseAsync())
            {
                publisher.Record(workspace, workspace + ".lock", [], "preferred", "fixture");
            }
            BuildCacheCleanupPlan plan = m_buildCacheCleanupPlanPlanner.Create(
                root,
                [publisher.Describe("workspace")],
                new BuildCachePolicy(0, 0, TimeSpan.FromSeconds(10)),
                retireAll: true
            );
            Assert.Single(plan.candidates);
            BuildCacheCleanupResult result = await plan.ExecuteAsync();
            Assert.Single(result.retired);
            Assert.False(Directory.Exists(workspace));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WorkingRegistrationRefusesToAdoptUnknownExistingPayload()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoUnownedWorkspace", Guid.NewGuid().ToString("N"));
        try
        {
            string cache = Path.Combine(root, "cache");
            string workspace = Path.Combine(cache, "unregistered");
            Directory.CreateDirectory(workspace);
            string payload = Path.Combine(workspace, "payload");
            File.WriteAllText(payload, "preserve");
            var publisher = new BuildCachePublisher(cache, BuildCacheArtifactRole.ReusableWorkspace);
            using FileLease activity = await publisher.AcquireUseAsync();
            using FileLease writing = await m_leases.AcquireAsync(workspace + ".lock", TimeSpan.FromSeconds(10));
            Assert.Throws<InvalidOperationException>(() => publisher.BeginWorkingDirectory(workspace, workspace + ".lock", null));
            Assert.Equal("preserve", File.ReadAllText(payload));
            Assert.Empty(Directory.EnumerateFiles(cache, "*.cache.json"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
