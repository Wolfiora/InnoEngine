using Inno.Editor.Annotations;
using Inno.Rendering.Assets;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Text;

namespace Inno.Editor.Avalonia;

[EditorTypeIcon(typeof(SceneAsset), IconIDs.C_SCENE)]
[EditorTypeIcon(typeof(GameScene), IconIDs.C_SCENE, typeof(SceneAsset))]
[EditorTypeIcon(typeof(GameObject), IconIDs.C_OBJECT)]
[EditorTypeIcon(typeof(GameComponent), IconIDs.C_COMPONENT)]
[EditorTypeIcon(typeof(GameSystem), IconIDs.C_COMPONENT)]
[EditorTypeIcon(typeof(Transform), IconIDs.C_TRANSFORM)]
[EditorTypeIcon(typeof(PrefabAsset), IconIDs.C_OBJECT)]
[EditorTypeIcon(typeof(ShaderAsset), IconIDs.C_SHADER)]
[EditorTypeIcon(typeof(TextureAsset), IconIDs.C_IMAGE)]
[EditorTypeIcon(typeof(MaterialAsset), IconIDs.C_MATERIAL)]
[EditorTypeIcon(typeof(FontAsset), IconIDs.C_FONT)]
[EditorTypeIcon(typeof(ScriptAssemblyDefinitionAsset), IconIDs.C_CODE)]
internal static class BuiltInTypeIcons;
