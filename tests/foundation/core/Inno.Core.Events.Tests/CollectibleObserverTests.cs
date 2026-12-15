using System;
using System.Runtime.Loader;
using Xunit;

namespace Inno.Core.Events.Tests;

public sealed class CollectibleObserverTests
{
    [Fact]
    public void UnloadImmediatelyRemovesPluginCallbacks()
    {
        var owner = new AssemblyLoadContext("observer", isCollectible: true);
        System.Reflection.Assembly assembly = owner.LoadFromAssemblyPath(typeof(CollectibleObserverTests).Assembly.Location);
        Action<Action> plugin = (Action<Action>)assembly.GetType(typeof(CollectibleObserverTests).FullName!)!
            .GetMethod(nameof(Forward))!
            .CreateDelegate(typeof(Action<Action>));
        var observers = new Inno.Core.Execution.CollectibleObservers<Action<Action>>();
        int calls = 0;
        observers.Add(plugin);
        observers.snapshot!.Invoke(() => calls++);
        Assert.Equal(1, calls);
        owner.Unload();
        Assert.Null(observers.snapshot);
        observers.snapshot?.Invoke(() => calls++);
        Assert.Equal(1, calls);
    }

    public static void Forward(Action callback) => callback();
}
