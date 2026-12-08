using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Icons.Tests;

public sealed class EditorTypeIconCatalogTests
{
    [Fact]
    public void ResolvesTypeAnnotationsAndSharedSceneOverridesThroughEditorHistory()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("InnoEditorIcons");
        try
        {
            using var modules = new ModuleHost(
                new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorTypeIconCatalogTests).Assembly) }
            );
            using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
            using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
            using var logs = new LogRouter();
            var context = new EditorContext(directory.FullName, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
            using var runtime = new EditorInteractionRuntime(context, types, logs, [types, serialization]);
            runtime.Start();

            EditorInteractions interactions = runtime.interactions;
            Assert.True(interactions.TryGetModule(out EditorSettings? settings));
            Assert.True(interactions.TryGetModule(out EditorTypeIconCatalog? icons));
            Assert.NotNull(settings);
            Assert.NotNull(icons);
            Guid sceneID = types.current.GetTypeRef(typeof(GameScene)).stableID;
            Guid sceneAssetID = types.current.GetTypeRef(typeof(SceneAsset)).stableID;
            Guid objectID = types.current.GetTypeRef(typeof(GameObject)).stableID;
            Guid componentID = types.current.GetTypeRef(typeof(IconBehavior)).stableID;
            Assert.Contains(icons.ReadTypes(), type => type.id == sceneAssetID);
            Assert.DoesNotContain(icons.ReadTypes(), type => type.id == sceneID);
            Assert.Equal(IconIDs.SCENE, icons.Resolve(sceneID, static _ => true));
            Assert.Equal(IconIDs.OBJECT, icons.Resolve(objectID, static _ => true));
            Assert.Equal("test:behavior", icons.Resolve(componentID, static _ => true));
            Assert.Null(icons.Resolve(componentID, static _ => false));

            const string C_PATH = "Editor/Appearance/Asset Icons/Icons";
            EditorSettingObject value = settings.Get(C_PATH);
            AssetIconSetting.Set(value, sceneAssetID, IconIDs.IMAGE);
            var edit = new EditorSettingsEdit
            {
                revision = settings.revision,
                catalogRevision = settings.catalogRevision,
                values = new() { [C_PATH] = value }
            };
            Assert.True(interactions.Execute(interactions.CreateRequest(SettingsActionIDs.APPLY_EDITOR, edit)).succeeded);
            Assert.Equal(IconIDs.IMAGE, icons.Resolve(sceneID, static _ => true));
            Assert.Equal(IconIDs.IMAGE, icons.Resolve(sceneAssetID, static _ => true));
            Assert.Equal(IconIDs.SCENE, icons.Resolve(sceneID, static id => id != IconIDs.IMAGE));
            Assert.True(interactions.history.Undo().succeeded);
            Assert.Equal(IconIDs.SCENE, icons.Resolve(sceneID, static _ => true));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
