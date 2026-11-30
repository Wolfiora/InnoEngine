using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

internal sealed class ProposedPropertyOwner : ISerializable
{
    private readonly ProposedPropertyValue m_value = new(new ProposedPropertyNumber(1));

    [SerializableProperty]
    public ProposedPropertyValue value
    {
        get => m_value;
        set => throw new InvalidOperationException("Presentation must never invoke the live owner setter.");
    }
}
