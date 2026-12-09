using System;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(ConsolePanel.ID, "Console", order: 400, menuPath: "Diagnostics")]
[Icon(IconIDs.CONSOLE)]
internal sealed class ConsolePanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaConsole>
{
    internal const string ID = "diagnostics.console";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    /// <inheritdoc/>
    protected override AvaloniaConsole CreateView(EditorContext context) => workbench().console;
}
