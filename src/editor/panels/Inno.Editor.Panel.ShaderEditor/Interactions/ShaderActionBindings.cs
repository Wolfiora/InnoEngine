using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorShortcut(ShaderActionIDs.C_SAVE, ShaderEditorCanvas.C_AREA, KeyCode.S, primary: true)]
[EditorShortcut(
    ShaderActionIDs.C_DELETE,
    ShaderEditorCanvas.C_AREA,
    KeyCode.Delete,
    arguments = typeof(ShaderSelectionShortcutArguments)
)]
[EditorShortcut(
    ShaderActionIDs.C_DELETE,
    ShaderEditorCanvas.C_AREA,
    KeyCode.Backspace,
    arguments = typeof(ShaderSelectionShortcutArguments)
)]
[EditorShortcut(
    ShaderActionIDs.C_CUT,
    ShaderEditorCanvas.C_AREA,
    KeyCode.X,
    primary: true,
    arguments = typeof(ShaderSelectionShortcutArguments)
)]
[EditorShortcut(
    ShaderActionIDs.C_COPY,
    ShaderEditorCanvas.C_AREA,
    KeyCode.C,
    primary: true,
    arguments = typeof(ShaderSelectionShortcutArguments)
)]
[EditorShortcut(
    ShaderActionIDs.C_PASTE,
    ShaderEditorCanvas.C_AREA,
    KeyCode.V,
    primary: true,
    arguments = typeof(ShaderPasteShortcutArguments)
)]
[EditorShortcut(
    ShaderActionIDs.C_DUPLICATE,
    ShaderEditorCanvas.C_AREA,
    KeyCode.D,
    primary: true,
    arguments = typeof(ShaderSelectionShortcutArguments)
)]
internal sealed class ShaderActionBindings;
