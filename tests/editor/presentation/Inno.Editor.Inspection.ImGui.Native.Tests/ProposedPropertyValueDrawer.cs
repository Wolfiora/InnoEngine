using Inno.Editor.Inspection.ImGui;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

[PropertyDrawer(typeof(ProposedPropertyValue))]
internal sealed class ProposedPropertyValueDrawer : IPropertyDrawer
{
    public void Draw(PropertyDrawContext context)
        => context.DrawInlineChild(
            "number",
            typeof(ProposedPropertyNumber),
            () => ((ProposedPropertyValue)context.GetValue()!).number,
            value => context.SetValue(new ProposedPropertyValue((ProposedPropertyNumber)value!))
        );
}
