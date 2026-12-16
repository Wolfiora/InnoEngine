using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Storage.FileSystem;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;
using Inno.Testing.Runtime;

namespace Inno.Storage.Tests;

public sealed class StorageTests
{
    private readonly StorageExecutionContext m_storageExecutionContext = new();

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.save")]
    [InlineData("com1")]
    [InlineData("LPT9")]
    [InlineData("../other")]
    public void ScopeRejectsNamesThatCannotBeMappedPortably(string value)
        => Assert.Throws<ArgumentException>(() => new StorageScope(value));

    [Fact]
    public async Task FileSystemAdapterAcceptsAnExplicitVolumeRoot()
    {
        string root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        using var storage = new FileSystemApplicationStorage(root);

        Assert.False(await storage.ExistsAsync(new StorageKey("InnoStorageProbe-" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public async Task AdmissionRejectsBeforeBackendAndAcceptedWriteOwnsItsBytes()
    {
        var backend = new PendingStorage();
        using StorageModule runtime = ModuleFixture.Start<StorageModule>(
            backend,
            new StorageRuntimeOptions(maxPendingOperations: 1, maxWriteBytes: 4)
        );
        byte[] source = [1, 2, 3];
        Task write = runtime.WriteAsync(new StorageKey("save"), source).AsTask();
        source[0] = 99;
        Assert.Equal(new byte[] { 1, 2, 3 }, backend.value.ToArray());
        Assert.Throws<InvalidOperationException>(() => runtime.ExistsAsync(new StorageKey("save")));
        Assert.Equal(1, runtime.pendingOperations);
        Assert.Equal(1, runtime.rejectedOperations);
        backend.completion.SetResult();
        Assert.True(SpinWait.SpinUntil(() => write.IsCompleted, TimeSpan.FromSeconds(5)));
        await write;
        Assert.False(await runtime.ExistsAsync(new StorageKey("save")));
        Assert.Equal(0, runtime.pendingOperations);
    }

    [Fact]
    public async Task RuntimeCancellationRetainsBackendUntilAcceptedWriteCompletes()
    {
        var backend = new PendingStorage();
        using StorageModule runtime = ModuleFixture.Start<StorageModule>(backend);
        Task write = runtime.WriteAsync(new StorageKey("save"), new byte[] { 1 }).AsTask();
        Assert.Throws<RetirementPendingException>(runtime.Dispose);
        Assert.True(backend.token.IsCancellationRequested);
        Assert.False(backend.disposed);
        Assert.Throws<InvalidOperationException>(() => runtime.WriteAsync(new StorageKey("later"), new byte[] { 2 }));
        backend.completion.SetResult();
        Assert.True(SpinWait.SpinUntil(() => write.IsCompleted, TimeSpan.FromSeconds(5)));
        await write;
        runtime.Dispose();
        Assert.True(backend.disposed);
    }

    [Fact]
    public async Task DirectAdapterDisposalDoesNotDestroyAnActiveWritesSemaphore()
    {
        string root = CreateTemporaryRoot();
        try
        {
            using var storage = new FileSystemApplicationStorage(root);
            Task write = storage.WriteAsync(new StorageKey("large"), new byte[8 * 1024 * 1024]).AsTask();
            storage.Dispose();
            await write;
            Assert.Equal(8 * 1024 * 1024, new FileInfo(Path.Combine(root, "large")).Length);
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
    public async Task FileSystemAdapterAtomicallyStoresAndListsValues()
    {
        string root = CreateTemporaryRoot();
        try
        {
            using var storage = new FileSystemApplicationStorage(root);
            var first = new StorageKey("saves/slot-1.bin");
            var second = new StorageKey("settings/user.bin");

            await storage.WriteAsync(first, new byte[] { 1, 2, 3 });
            await storage.WriteAsync(second, new byte[] { 4 });

            Assert.Equal(new byte[] { 1, 2, 3 }, await storage.ReadAsync(first));
            Assert.Equal([first], await storage.ListAsync(new StorageKey("saves")));
            Assert.True(await storage.DeleteAsync(first));
            Assert.False(await storage.ExistsAsync(first));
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
    public void StorageKeyRejectsEscapingAndAmbiguousPaths()
    {
        Assert.Throws<ArgumentException>(() => new StorageKey("../outside"));
        Assert.Throws<ArgumentException>(() => new StorageKey("root//value"));
        Assert.Throws<ArgumentException>(() => new StorageKey("/absolute"));
        Assert.Throws<ArgumentException>(() => new StorageKey("C:/absolute"));
    }

    [Fact]
    public void ExecutionScopesRequireLastInFirstOutDisposal()
    {
        string firstRoot = CreateTemporaryRoot();
        string secondRoot = CreateTemporaryRoot();
        try
        {
            using var first = new FileSystemApplicationStorage(firstRoot);
            using var second = new FileSystemApplicationStorage(secondRoot);
            IDisposable outer = m_storageExecutionContext.EnterScope(first);
            IDisposable inner = m_storageExecutionContext.EnterScope(second);
            Assert.Same(second, StorageExecutionContext.current);
            Assert.Throws<InvalidOperationException>(outer.Dispose);
            inner.Dispose();
            outer.Dispose();
            Assert.Throws<InvalidOperationException>(() => _ = StorageExecutionContext.current);
        }
        finally
        {
            if (Directory.Exists(firstRoot))
            {
                Directory.Delete(firstRoot, recursive: true);
            }
            if (Directory.Exists(secondRoot))
            {
                Directory.Delete(secondRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void RuntimeModuleBindsStorageForTheCompleteFrame()
    {
        string root = CreateTemporaryRoot();
        try
        {
            using EngineHost host = new EngineHostBuilder()
                .UseMetadataSources(
                    new DotNetAssemblyCatalogSource(typeof(StorageTests).Assembly),
                    new ReflectionTypeCatalogSource(),
                    new ReflectionSerializationMetadataSource()
                )
                .Build();
            var options = new RuntimeSessionOptions
            {
                kind = RuntimeSessionKind.Play,
                applicationID = "tests.storage",
                createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "tests.storage"), "Logs")),
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                createServices = (
                    _,
                    _
                ) =>
                [
                    RuntimeModuleFactory.For<StorageModule>(),
                    RuntimeModuleFactory.For<StorageProbe>(),
                    new FileSystemApplicationStorage(Path.Combine(root, "tests.storage", "Storage"))
                ]
            };

            using (RuntimeSession session = host.CreateSession(options))
            {
                Assert.True(session.modules.Get<StorageProbe>().isStarted);
                session.Tick(0.01f);
            }

            Assert.Throws<InvalidOperationException>(() => _ = StorageExecutionContext.current);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static string CreateTemporaryRoot()
        => Path.Combine(Path.GetTempPath(), "InnoStorageTests", Guid.NewGuid().ToString("N"));

    [RuntimeModule("tests.storage.probe", dependencies = ["inno.runtime.storage"])]
    private sealed class StorageProbe : RuntimeModule
    {
        protected override void OnUpdate(RuntimeContext context) => Assert.NotNull(StorageExecutionContext.current);
    }

    private sealed class PendingStorage : IApplicationStorage, IDisposable
    {
        public ValueTask WriteAsync(
            StorageKey key,
            ReadOnlyMemory<byte> value,
            CancellationToken cancellationToken = default
        ) {
            token = cancellationToken;
            this.value = value;
            return new ValueTask(completion.Task);
        }

        public ValueTask<bool> ExistsAsync(
            StorageKey key,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(false);

        public ValueTask<byte[]?> ReadAsync(
            StorageKey key,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult<byte[]?>(null);

        public ValueTask<bool> DeleteAsync(
            StorageKey key,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(false);

        public ValueTask<IReadOnlyList<StorageKey>> ListAsync(
            StorageKey? prefix = null,
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult<IReadOnlyList<StorageKey>>([]);

        public void Dispose() => disposed = true;

        internal TaskCompletionSource completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken token { get; private set; }
        internal bool disposed { get; private set; }
        internal ReadOnlyMemory<byte> value { get; private set; }
    }
}
