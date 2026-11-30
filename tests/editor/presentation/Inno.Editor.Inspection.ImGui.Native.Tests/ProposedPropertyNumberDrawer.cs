using Inno.Editor.Inspection.ImGui;

namespace Inno.Editor.Inspection.ImGui.Native.Tests;

[PropertyDrawer(typeof(ProposedPropertyNumber))]
internal sealed class ProposedPropertyNumberDrawer : IPropertyDrawer
{
    public void Draw(PropertyDrawContext context) => context.SetValue(new ProposedPropertyNumber(7));
}
