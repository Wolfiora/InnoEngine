using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Inno.Content;

namespace Inno.Adapter.Content.FileSystem.Tests;

public sealed class ContentCacheRetirementTests
{
    [Fact]
    public async Task RepairKeepsAnOldReaderGenerationUntilItsLastStreamCloses()
    {
        using var fixture = new ContentCacheFixture();
        FileContentStore old = await fixture.preparation.PrepareAsync(fixture.source);
        string oldDirectory = fixture.current;
        ContentReadLease lease = old.Acquire(new ContentKey("Artifacts/aa/bb/data"));
        using Stream input = lease.OpenRead();
        lease.Dispose();
        old.Dispose();
        Assert.Throws<ObjectDisposedException>(() => old.Acquire(new ContentKey("Artifacts/aa/bb/data")));
        File.WriteAllText(Path.Combine(oldDirectory, "unindexed"), "invalidates generation");
        using FileContentStore replacement = await fixture.preparation.PrepareAsync(fixture.source);
        Assert.NotEqual(oldDirectory, fixture.current);
        Assert.True(Directory.Exists(oldDirectory));
        var bytes = new byte[3];
        input.ReadExactly(bytes);
        Assert.Equal(new byte[] { 4, 5, 6 }, bytes);
        input.Dispose();
        using FileContentStore afterRetirement = await fixture.preparation.PrepareAsync(fixture.source);
        Assert.False(Directory.Exists(oldDirectory));
    }
}
