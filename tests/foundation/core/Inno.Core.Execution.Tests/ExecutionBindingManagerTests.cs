using System;
using System.Threading;
using Xunit;

namespace Inno.Core.Execution.Tests;

public sealed class ExecutionBindingManagerTests
{
    [Fact]
    public void ProcessOwnerRejectsDuplicateContractsAndRetiresNestedScopesInOrder()
    {
        ExecutionBindingManager manager = ExecutionBindingManager.instance;
        Assert.Same(manager, ExecutionBindingManager.instance);
        using IDisposable outer = manager.Enter<Key, string>("outer");
        Assert.Throws<InvalidOperationException>(() => manager.Enter<Key, int>(1));
        using IDisposable inner = manager.Enter<Key, string>("inner");
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Equal("inner", manager.Resolve<Key, string>());
        inner.Dispose();
        Assert.Equal("outer", manager.Resolve<Key, string>());
        outer.Dispose();
        Assert.False(manager.TryGet<Key, string>(out _));
    }

    [Fact]
    public void NestedSessionCannotBorrowAnotherSessionServiceOrReviveItsExpiredBinding()
    {
        ExecutionBindingManager manager = ExecutionBindingManager.instance;
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        using IDisposable scope = manager.EnterSession(first.Token);
        using IDisposable service = manager.Enter<Key, string>("first");
        using (manager.EnterSession(second.Token))
        {
            Assert.False(manager.TryGet<Key, string>(out _));
            Assert.Throws<InvalidOperationException>(() => manager.Resolve<Key, string>());
            using IDisposable nested = manager.Enter<Key, string>("second");
            Assert.Equal("second", manager.Resolve<Key, string>());
            first.Cancel();
        }
        Assert.False(manager.TryGet<Key, string>(out _));
        Assert.Throws<ObjectDisposedException>(() => manager.Resolve<Key, string>());
        Assert.Throws<ObjectDisposedException>(() => manager.Enter<Key, string>("late"));
    }

    private sealed class Key;
}
