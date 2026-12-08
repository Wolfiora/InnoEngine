using System;
using System.Collections.Generic;
using Inno.Editor.Annotations;
using Inno.Rendering.Assets;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Compiler;
using Inno.Text;

namespace Inno.Editor.Icons;

internal static class BuiltInTypeIcons
{
    internal static readonly IReadOnlyDictionary<Type, string> DEFAULTS = new Dictionary<Type, string>
    {
        [typeof(SceneAsset)] = IconIDs.SCENE,
        [typeof(GameScene)] = IconIDs.SCENE,
        [typeof(GameObject)] = IconIDs.OBJECT,
        [typeof(GameComponent)] = IconIDs.COMPONENT,
        [typeof(GameSystem)] = IconIDs.COMPONENT,
        [typeof(Transform)] = IconIDs.TRANSFORM,
        [typeof(PrefabAsset)] = IconIDs.OBJECT,
        [typeof(ShaderAsset)] = IconIDs.SHADER,
        [typeof(TextureAsset)] = IconIDs.IMAGE,
        [typeof(MaterialAsset)] = IconIDs.MATERIAL,
        [typeof(FontAsset)] = IconIDs.FONT,
        [typeof(ScriptAssemblyDefinitionAsset)] = IconIDs.CODE
    };

    internal static readonly IReadOnlyDictionary<Type, Type> SETTING_TYPES = new Dictionary<Type, Type>
    {
        [typeof(GameScene)] = typeof(SceneAsset)
    };
}
