using Inno.Core.Input;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Panel.Inspector;

[EditorMenu(SceneActionIDs.C_REMOVE_COMPONENT, InspectorInteractionIDs.C_COMPONENT_AREA, "Remove Component", order: 200)]
[EditorMenu(SceneActionIDs.C_REMOVE_SYSTEM, InspectorInteractionIDs.C_SYSTEM_AREA, "Remove System", order: 200)]
[EditorMenu(SceneActionIDs.C_RESET_COMPONENT, InspectorInteractionIDs.C_COMPONENT_AREA, "Reset Component", order: 100)]
[EditorMenu(SceneActionIDs.C_RESET_SYSTEM, InspectorInteractionIDs.C_SYSTEM_AREA, "Reset System", order: 100)]
internal sealed class InspectorActionBindings;
