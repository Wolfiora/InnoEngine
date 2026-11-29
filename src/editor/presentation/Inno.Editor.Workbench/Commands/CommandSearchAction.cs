using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Workbench;

[EditorAction(
    GlobalInteractionIDs.C_FIND_COMMAND,
    description = "Opens the command search popup."
)]
[EditorMenu(GlobalInteractionIDs.C_FIND_COMMAND, GlobalInteractionIDs.C_MAIN_MENU_AREA, "Tools/Find Command...", order: 0)]
[EditorShortcut(GlobalInteractionIDs.C_FIND_COMMAND, KeyCode.P, KeyModifier.Shift, primary: true)]
internal sealed class CommandSearchAction(CommandSearchModule commands) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => commands.isOpen ? EditorActionAvailability.Unavailable("Command search is already open.") : EditorActionAvailability.available;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        commands.Open();
        return EditorActionResult.Success();
    }
}
