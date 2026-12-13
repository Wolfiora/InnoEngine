using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;

namespace Inno.Assets.Tests;

public sealed class AssetExecutionContextTests
{
    private readonly AssetExecutionContext m_assetExecutionContext = new();

    [Fact]
    public void AssetsWithoutAnExecutionScopeFailsExplicitly()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "missing.txt")));

        Assert.Contains("execution scope is available", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedScopesRestoreThePreviousLookup()
    {
        var outerAsset = new TextAsset();
        var innerAsset = new TextAsset();
        var outer = new FixedAssetLookup(outerAsset);
        var inner = new FixedAssetLookup(innerAsset);

        using (m_assetExecutionContext.EnterScope(outer))
        {
            Assert.Same(outerAsset, Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "value.txt")));
            using (m_assetExecutionContext.EnterScope(inner))
            {
                Assert.Same(innerAsset, Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "value.txt")));
            }
            Assert.Same(outerAsset, Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "value.txt")));
        }
    }

    [Fact]
    public void ScopesDisposedOutOfOrderAreRejectedWithoutLosingTheActiveLookup()
    {
        var outer = new FixedAssetLookup(new TextAsset());
        var inner = new FixedAssetLookup(new TextAsset());
        IDisposable outerScope = m_assetExecutionContext.EnterScope(outer);
        IDisposable innerScope = m_assetExecutionContext.EnterScope(inner);

        try
        {
            Assert.Throws<InvalidOperationException>(outerScope.Dispose);
            Assert.Same(inner, AssetExecutionContext.current);
        }
        finally
        {
            innerScope.Dispose();
            outerScope.Dispose();
        }
    }

    [Fact]
    public void CapturedFlowCannotAccessRetiredLookupOrItsReplacement()
    {
        ExecutionContext captured;
        using (m_assetExecutionContext.EnterScope(new FixedAssetLookup(new TextAsset())))
        {
            captured = ExecutionContext.Capture()!;
        }
        var replacement = new FixedAssetLookup(new TextAsset());
        using IDisposable scope = m_assetExecutionContext.EnterScope(replacement);
        ExecutionContext.Run(captured, static _ =>
        {
            Assert.Throws<InvalidOperationException>(() => Assets.Load<TextAsset>(new AssetPath("value.txt")));
        }, null);
        Assert.Same(replacement, AssetExecutionContext.current);
    }

    [Fact]
    public async Task ParallelAsyncFlowsResolveTheirOwnLookups()
    {
        var firstAsset = new TextAsset();
        var secondAsset = new TextAsset();

        Task<TextAsset> first = ResolveAsync(new FixedAssetLookup(firstAsset));
        Task<TextAsset> second = ResolveAsync(new FixedAssetLookup(secondAsset));

        Assert.Same(firstAsset, await first);
        Assert.Same(secondAsset, await second);
    }

    private static async Task<TextAsset> ResolveAsync(IAssetLookup lookup)
    {
        var assetExecutionContext = new AssetExecutionContext();
        using IDisposable scope = assetExecutionContext.EnterScope(lookup);
        await Task.Yield();
        return Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "value.txt"));
    }

    private sealed class FixedAssetLookup(AssetObject asset) : IAssetLookup
    {
        public TAsset Load<TAsset>(AssetPath path)
            where TAsset : AssetObject
                => Cast<TAsset>();

        public TAsset Load<TAsset>(Guid persistentID)
            where TAsset : AssetObject
                => Cast<TAsset>();

        public bool TryLoad<TAsset>(
            AssetPath path,
            out TAsset? loadedAsset
        ) where TAsset : AssetObject
        {
            loadedAsset = Cast<TAsset>();
            return true;
        }

        public bool TryLoad<TAsset>(
            Guid persistentID,
            out TAsset? loadedAsset
        ) where TAsset : AssetObject
        {
            loadedAsset = Cast<TAsset>();
            return true;
        }

        private TAsset Cast<TAsset>()
            where TAsset : AssetObject
                => Assert.IsType<TAsset>(asset);
    }
}
