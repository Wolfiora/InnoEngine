using System;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[StableTypeID("c6b77335-ec60-4317-9a6a-d6556746a7a3")]
public sealed class ActionWorkflowComponent : GameComponent
{
    private int m_amount;

    public bool rejectAnswer { get; set; }

    [SerializableProperty]
    [Range(0, 100)]
    public int amount
    {
        get => m_amount;
        set
        {
            if (rejectAnswer && value == 42)
            {
                throw new InvalidOperationException("This target rejects the answer.");
            }
            m_amount = value;
        }
    }

    [SerializableProperty]
    public GameObject? linked { get; set; }

    [SerializableProperty]
    public ActionPropertyValue? details { get; set; }

    [SerializableProperty]
    [InspectorReadOnly]
    public int locked { get; set; }

    protected override void Reset() => amount = 0;
}
