using System;

namespace Inno.Scene.Tests;

public sealed class InitialStateBehavior : GameBehavior
{
    public int value { get; set; }
    public int observedAwake { get; private set; } = -1;
    public bool failActivation { get; set; }

    protected override void Awake()
    {
        observedAwake = value;
        if (failActivation)
        {
            throw new InvalidOperationException("Candidate activation failed.");
        }
    }
}
