using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(ConsolePanel.C_ID, "Console", order: 400, menuPath: "Diagnostics")]
internal sealed class ConsolePanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaConsole>
{
    internal const string C_ID = "diagnostics.console";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    internal override string panelGlyph => EditorIcons.CONSOLE;

    /// <inheritdoc/>
    protected override AvaloniaConsole CreateView(EditorContext context) => workbench().console;
}
