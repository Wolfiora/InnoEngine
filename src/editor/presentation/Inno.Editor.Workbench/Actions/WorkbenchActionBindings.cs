using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Workbench;

[EditorMenu(GlobalInteractionIDs.C_UNDO, GlobalInteractionIDs.C_MAIN_MENU_AREA, "Edit/Undo", order: 100)]
[EditorShortcut(GlobalInteractionIDs.C_UNDO, KeyCode.Z, primary: true)]
[EditorMenu(GlobalInteractionIDs.C_REDO, GlobalInteractionIDs.C_MAIN_MENU_AREA, "Edit/Redo", order: 110)]
[EditorShortcut(GlobalInteractionIDs.C_REDO, KeyCode.Z, KeyModifier.Shift, primary: true)]
[EditorShortcut(GlobalInteractionIDs.C_REDO, KeyCode.Y, primary: true)]
internal sealed class WorkbenchActionBindings;
