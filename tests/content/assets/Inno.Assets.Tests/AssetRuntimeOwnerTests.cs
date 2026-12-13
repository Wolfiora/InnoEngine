using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using Inno.Assets;

namespace Inno.Assets.Tests;

public sealed class AssetRuntimeOwnerTests
{
    [Fact]
    public void ForeignOwnerCannotMutateOrReleaseCanonicalAsset()
    {
        var first = new AssetRuntimeOwner();
        var foreign = new AssetRuntimeOwner();
        var asset = new TestAsset();
        first.Initialize(asset, new AssetPath(new AssetSourceID(), "one.bin"), "one", new byte[] { 1 }, false, 1);
        Assert.Throws<InvalidOperationException>(() => foreign.Release(asset));
        Assert.Throws<InvalidOperationException>(() => foreign.UpdateAssetPath(asset, new AssetPath(new AssetSourceID(), "two.bin")));
        Assert.Equal(1, asset.runtimePayload.Span[0]);
        first.Release(asset);
        first.Release(asset);
        Assert.Equal(1, asset.unloadCount);
    }

    [Fact]
    public void FailedPayloadHookDoesNotPublishCandidateState()
    {
        var owner = new AssetRuntimeOwner();
        var asset = new TestAsset();
        owner.Initialize(asset, new AssetPath(new AssetSourceID(), "one.bin"), "one", new byte[] { 1 }, false, 1);
        asset.fail = true;
        Assert.Throws<InvalidOperationException>(
            () => owner.Initialize(asset, new AssetPath(new AssetSourceID(), "two.bin"), "two", new byte[] { 2 }, true, 2)
        );
        Assert.Equal(1, asset.contentVersion);
        Assert.False(asset.isMissing);
        Assert.Equal("one", owner.GetSourceHash(asset));
        Assert.Equal(1, asset.runtimePayload.Span[0]);
        owner.Release(asset);
    }

    [Fact]
    public void ArtifactRetentionCountsIndependentIdempotentLeases()
    {
        var retention = new ArtifactRetention();
        var artifact = new AssetArtifactInfo(new AssetArtifactKey(new string('A', 64)), "runtime", "HASH", 0);
        using ArtifactLease first = retention.Retain(artifact, static () => Stream.Null);
        using ArtifactLease second = retention.Retain(artifact, static () => Stream.Null);
        Assert.Single(retention.GetRetainedKeys());
        Assert.Throws<NotSupportedException>(() => ((IList<AssetArtifactKey>)retention.GetRetainedKeys()).Clear());
        first.Dispose();
        first.Dispose();
        Assert.Single(retention.GetRetainedKeys());
        second.Dispose();
        Assert.Empty(retention.GetRetainedKeys());
    }

    private sealed class TestAsset : AssetObject
    {
        internal bool fail;
        internal int unloadCount;

        protected override void OnRuntimePayloadChanged(
            ReadOnlyMemory<byte> previousPayload,
            ReadOnlyMemory<byte> currentPayload
        ) {
            if (fail) throw new InvalidOperationException("Rejected payload.");
        }

        protected override void OnUnloading() => unloadCount++;
    }
}
