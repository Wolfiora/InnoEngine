using Inno.Core.Input;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.FileBrowser;

[EditorMenu(AssetActionIDs.C_DELETE, FileBrowserInteractionIDs.C_AREA, "Delete", order: 200)]
[EditorShortcut(AssetActionIDs.C_DELETE, FileBrowserInteractionIDs.C_AREA, KeyCode.Delete)]
internal sealed class AssetActionBindings;
