using System;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Interactions.Tests;

[StableTypeID("9ea6d04d-4ed3-48f3-ac3a-b09372a575ab")]
internal sealed class BatchValidationComponent : GameComponent
{
    private int m_value;

    [SerializableProperty]
    public int value
    {
        get => m_value;
        set
        {
            if (rejectAnswer && value == 42)
            {
                throw new InvalidOperationException("The current owner rejected this batch value.");
            }
            m_value = value;
        }
    }

    [SerializableProperty]
    public bool rejectAnswer { get; set; }
}
