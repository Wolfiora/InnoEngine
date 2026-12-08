using Inno.Editor.Annotations;
using Inno.Rendering.Assets;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Text;

namespace Inno.Editor.Avalonia;

[EditorTypeIcon(typeof(SceneAsset), IconIDs.SCENE)]
[EditorTypeIcon(typeof(GameScene), IconIDs.SCENE, typeof(SceneAsset))]
[EditorTypeIcon(typeof(GameObject), IconIDs.OBJECT)]
[EditorTypeIcon(typeof(GameComponent), IconIDs.COMPONENT)]
[EditorTypeIcon(typeof(GameSystem), IconIDs.COMPONENT)]
[EditorTypeIcon(typeof(Transform), IconIDs.TRANSFORM)]
[EditorTypeIcon(typeof(PrefabAsset), IconIDs.OBJECT)]
[EditorTypeIcon(typeof(ShaderAsset), IconIDs.SHADER)]
[EditorTypeIcon(typeof(TextureAsset), IconIDs.IMAGE)]
[EditorTypeIcon(typeof(MaterialAsset), IconIDs.MATERIAL)]
[EditorTypeIcon(typeof(FontAsset), IconIDs.FONT)]
[EditorTypeIcon(typeof(ScriptAssemblyDefinitionAsset), IconIDs.CODE)]
internal static class BuiltInTypeIcons;
