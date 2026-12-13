using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Content;
using Inno.Core.IO;

namespace Inno.Adapter.Content.FileSystem.Tests;

public sealed class ContentCachePublicationTests
{
    private readonly FileLeaseSource m_leases = new();

    [Fact]
    public async Task SourceFailurePreservesThePreviousPointerAndRemovesIncompleteStaging()
    {
        using var fixture = new ContentCacheFixture();
        using (FileContentStore initial = await fixture.preparation.PrepareAsync(fixture.source))
        {
        }
        string previous = fixture.current;
        File.Delete(Path.Combine(previous, "Artifacts", "aa", "bb", "data"));
        fixture.source.onRead = () => throw new IOException("Expected source failure.");
        await Assert.ThrowsAsync<IOException>(() => fixture.preparation.PrepareAsync(fixture.source).AsTask());
        Assert.Equal(previous, fixture.current);
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.cache, "staging")));
        fixture.source.onRead = null;
        using FileContentStore repaired = await fixture.preparation.PrepareAsync(fixture.source);
        Assert.NotEqual(previous, fixture.current);
    }

    [Fact]
    public async Task AWriterLeaseEnforcesBoundedWaitingAndCancellationWithoutChangingContent()
    {
        using var fixture = new ContentCacheFixture();
        using FileLease writer = await m_leases.AcquireAsync(
            Path.Combine(fixture.cache, "install.lock"),
            TimeSpan.Zero
        );
        var options = new FileContentCacheOptions(fixture.root, TimeSpan.FromMilliseconds(40));
        var preparation = new FileContentPreparation(options);
        await Assert.ThrowsAsync<TimeoutException>(() => preparation.PrepareAsync(fixture.source).AsTask());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.preparation.PrepareAsync(fixture.source, cancellation.Token).AsTask());
        Assert.False(File.Exists(Path.Combine(fixture.cache, "current")));
    }

    [Fact]
    public async Task UnknownOldGenerationOwnershipIsReportedAfterTheNewContentHasCommitted()
    {
        using var fixture = new ContentCacheFixture();
        using (FileContentStore initial = await fixture.preparation.PrepareAsync(fixture.source))
        {
        }
        string previous = fixture.current;
        File.Delete(Path.Combine(fixture.cache, "leases", Path.GetFileName(previous) + ".lock"));
        using FileContentStore repaired = await fixture.preparation.PrepareAsync(fixture.source);
        Assert.NotEqual(previous, fixture.current);
        Assert.NotEmpty(repaired.retirementDiagnostics);
        using ContentReadLease lease = repaired.Acquire(new ContentKey("Artifacts/aa/bb/data"));
        using Stream input = lease.OpenRead();
        Assert.Equal(4, input.ReadByte());
        Assert.True(Directory.Exists(previous));
    }
}
