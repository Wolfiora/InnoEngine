using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Adapter.Content.FileSystem.Tests;

public sealed class ContentCacheCancellationTests
{
    [Fact]
    public async Task CancellationDuringCopyDiscardsCandidateAndPreservesThePreviousPointer()
    {
        using var fixture = new ContentCacheFixture();
        using (FileContentStore first = await fixture.preparation.PrepareAsync(fixture.source))
        {
        }
        string previous = fixture.current;
        File.Delete(Path.Combine(previous, "AssetDatabase", "Catalog.snapshot"));
        using var cancellation = new CancellationTokenSource();
        fixture.source.onRead = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.preparation.PrepareAsync(fixture.source, cancellation.Token).AsTask()
        );
        Assert.Equal(previous, fixture.current);
        Assert.Empty(Directory.GetDirectories(Path.Combine(fixture.cache, "staging")));
        fixture.source.onRead = null;
        using FileContentStore repaired = await fixture.preparation.PrepareAsync(fixture.source);
        Assert.NotEqual(previous, fixture.current);
    }

    [Fact]
    public async Task PriorCancellationCreatesNoCacheDirectory()
    {
        using var fixture = new ContentCacheFixture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.preparation.PrepareAsync(fixture.source, new CancellationToken(true)).AsTask()
        );
        Assert.False(Directory.Exists(fixture.root));
    }
}
