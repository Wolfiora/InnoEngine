using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Storage;

namespace Inno.Storage.Tests;

public sealed class TransientStorageTests
{
    [Fact]
    public async Task SandboxesAndReturnedSnapshotsAreIndependent()
    {
        using var first = new TransientApplicationStorage();
        using var second = new TransientApplicationStorage();
        var key = new StorageKey("saves/slot");
        byte[] original = [1, 2];
        await first.WriteAsync(key, original);
        original[0] = 9;
        byte[] snapshot = (await first.ReadAsync(key))!;
        Assert.Equal(new byte[] { 1, 2 }, snapshot);
        snapshot[0] = 8;
        Assert.Equal(new byte[] { 1, 2 }, await first.ReadAsync(key));
        Assert.Null(await second.ReadAsync(key));
        await second.WriteAsync(key, new byte[] { 3 });
        first.Dispose();
        Assert.Equal(new byte[] { 3 }, await second.ReadAsync(key));
        Assert.Equal(new byte[] { 8, 2 }, snapshot);
        Assert.Throws<ObjectDisposedException>(() => first.ReadAsync(key));
    }

    [Fact]
    public async Task FailedReplacementPreservesOldValueAndDeleteRestoresCapacity()
    {
        using var storage = new TransientApplicationStorage(maxBytes: 3, maxKeys: 2);
        var key = new StorageKey("save");
        await storage.WriteAsync(key, new byte[] { 1, 2, 3 });
        Assert.Throws<IOException>(() => storage.WriteAsync(key, new byte[] { 4, 5, 6, 7 }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => storage.WriteAsync(key, new byte[] { 9 }, cancellation.Token));
        Assert.Equal(new byte[] { 1, 2, 3 }, await storage.ReadAsync(key));
        await storage.WriteAsync(key, new byte[] { 4 });
        await storage.WriteAsync(new StorageKey("second"), new byte[] { 5, 6 });
        Assert.Throws<IOException>(() => storage.WriteAsync(new StorageKey("third"), ReadOnlyMemory<byte>.Empty));
        Assert.True(await storage.DeleteAsync(key));
        await storage.WriteAsync(new StorageKey("third"), new byte[] { 7 });
        Assert.False(await storage.DeleteAsync(key));
    }

    [Fact]
    public async Task PrefixListingIsOrderedIndependentAndRejectsDefaultKeys()
    {
        using var storage = new TransientApplicationStorage();
        await storage.WriteAsync(new StorageKey("saves/z"), ReadOnlyMemory<byte>.Empty);
        await storage.WriteAsync(new StorageKey("saves2/a"), ReadOnlyMemory<byte>.Empty);
        await storage.WriteAsync(new StorageKey("saves/a"), ReadOnlyMemory<byte>.Empty);
        IReadOnlyList<StorageKey> snapshot = await storage.ListAsync(new StorageKey("saves"));
        Assert.Equal(new[] { new StorageKey("saves/a"), new StorageKey("saves/z") }, snapshot);
        await storage.DeleteAsync(new StorageKey("saves/a"));
        Assert.Equal(2, snapshot.Count);
        Assert.Throws<ArgumentException>(() => storage.ReadAsync(default));
        Assert.Throws<ArgumentException>(() => storage.ListAsync(default(StorageKey)));
    }
}
