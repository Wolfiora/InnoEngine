using System;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Interactions.Tests;

[StableTypeID("9746f7aa-8f18-4d7a-818c-bd921f268975")]
internal sealed class RejectedHistoryComponent : GameComponent
{
    internal static bool reject;
    private int m_value;

    [SerializableProperty]
    public int value
    {
        get => m_value;
        set
        {
            if (reject && value == 42)
            {
                throw new InvalidOperationException("The current extension rejects this value.");
            }
            m_value = value;
        }
    }
}
