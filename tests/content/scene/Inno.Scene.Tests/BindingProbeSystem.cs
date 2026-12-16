using System;
using Xunit;
using Inno.Core.Identity;
using Inno.Scene.Components;

namespace Inno.Scene.Tests;

[AllowMultipleSystem]
public sealed class BindingProbeSystem : GameSystem
{
    public GameObject? removed { get; init; }
    public GameObject? added { get; private set; }
    public bool failOnDestroy { get; init; }

    protected override void OnUpdate()
    {
        if (removed is null)
        {
            return;
        }

        added = scene.CreateObject("Pending");
        Assert.Same(removed, Assert.Single(GetObjects()));
        Assert.Null(SceneManager.FindCommitted<GameObject>(added.identity.persistentID));
        Assert.Null(SceneManager.FindCommitted<Transform>(added.transform.identity.runtimeIdentity!.Value));
        RuntimeIdentity registration = removed.identity.runtimeIdentity!.Value;
        Assert.True(scene.DestroyObject(removed));
        Assert.Null(SceneManager.FindCommitted<GameObject>(registration));
    }

    protected override void OnDestroy()
    {
        if (failOnDestroy)
        {
            throw new InvalidOperationException("System retirement failed.");
        }
    }
}
