using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Animation;
using Inno.Assets;
using Inno.Audio;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.UI;

namespace Inno.Editor.Icons.Tests;

public sealed class EditorTypeIconCatalogTests
{
    [Fact]
    public void ResolvesDeclaredIconsAndEditorOwnedCoreTypeIcons()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("InnoEditorIcons");
        try
        {
            using var modules = new ModuleHost(
                new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorTypeIconCatalogTests).Assembly) }
            );
            using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
            using var logs = new LogRouter();
            var context = new EditorContext(directory.FullName, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
            using var runtime = new EditorInteractionRuntime(
                context,
                types,
                logs,
                [types],
                builtIns: [EditorModuleRegistration.Create(static () => new EditorTypeIconCatalog())]
            );
            runtime.Start();

            Assert.True(runtime.interactions.TryGetModule(out EditorTypeIconCatalog? icons));
            Assert.NotNull(icons);
            Assert.Equal(IconIDs.SCENE, icons.Get<GameScene>());
            Assert.Equal(IconIDs.SCENE, icons.Get<SceneAsset>());
            Assert.Equal(IconIDs.OBJECT, icons.Get<GameObject>());
            Assert.Equal(IconIDs.SYSTEM, icons.Get<GameSystem>());
            Assert.Equal(IconIDs.PREFAB, icons.Get<PrefabAsset>());
            Assert.Equal(IconIDs.GEOMETRY, icons.Get<GeometryAsset>());
            Assert.Equal(IconIDs.SHADER_FUNCTION, icons.Get<ShaderFunctionAsset>());
            Assert.Equal(IconIDs.RENDER_PIPELINE, icons.Get<RenderPipelineAsset>());
            Assert.Equal(IconIDs.TEXTURE, icons.Get<TextureAsset>());
            Assert.Equal(IconIDs.ANIMATION_CLIP, icons.Get<AnimationClipAsset>());
            Assert.Equal(IconIDs.AUDIO, icons.Get<AudioClipAsset>());
            Assert.Equal(IconIDs.AUDIO_MIXER, icons.Get<AudioMixerAsset>());
            Assert.Equal(IconIDs.UI_DOCUMENT, icons.Get<UIDocumentAsset>());
            Assert.Equal(IconIDs.SCRIPT, icons.Get<ScriptSourceAsset>());
            Assert.Equal(IconIDs.SCRIPT_ASSEMBLY, icons.Get<ScriptAssemblyDefinitionAsset>());
            Assert.Equal(IconIDs.TEXT, icons.Get<TextAsset>());
            Assert.Equal(IconIDs.BINARY, icons.Get<BinaryAsset>());
            Assert.Equal(IconIDs.CAMERA, icons.Get<IconBehavior>());
            Guid behaviorID = types.GetTypeRef(typeof(IconBehavior)).stableID;
            Assert.Equal(IconIDs.CAMERA, icons.Get(behaviorID));
            Assert.Null(icons.Get<GameBehavior>());
            Assert.Null(icons.Get(Guid.Empty));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
