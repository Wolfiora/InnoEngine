using System.Collections.Generic;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

[PropertyDrawer(typeof(AttributeValue), priority: 10_000)]
internal sealed class AttributeValueDrawer : IPropertyDrawer
{
    public void Draw(PropertyDrawContext context)
        => observations.Add($"{context.label}:{context.isReadOnly}:{context.minimum}:{context.maximum}");

    internal static List<string> observations { get; } = [];
}
