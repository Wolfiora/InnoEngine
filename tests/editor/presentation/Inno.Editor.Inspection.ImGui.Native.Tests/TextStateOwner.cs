using Inno.Core.Serialization;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

internal sealed class TextStateOwner : ISerializable
{
    [SerializableProperty]
    public TextStateValue value { get; set; } = new("Unset");
}
