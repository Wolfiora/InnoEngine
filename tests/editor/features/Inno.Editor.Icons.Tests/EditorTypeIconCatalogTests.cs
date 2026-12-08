using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Annotations;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Icons.Tests;

public sealed class EditorTypeIconCatalogTests
{
    [Fact]
    public void RegistersOneIconPerTypeUntilItsLeaseIsDisposed()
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
            using var runtime = new EditorInteractionRuntime(context, types, logs, [types]);
            runtime.Start();

            Assert.True(runtime.interactions.TryGetModule(out EditorTypeIconCatalog? icons));
            Assert.NotNull(icons);
            Assert.Equal(IconIDs.SCENE, icons.Get<GameScene>());
            Assert.Equal(IconIDs.SCENE, icons.Get<SceneAsset>());
            Assert.Equal(IconIDs.OBJECT, icons.Get<GameObject>());
            Guid behaviorID = types.GetTypeRef(typeof(IconBehavior)).stableID;
            Assert.Null(icons.Get<IconBehavior>());
            using (icons.Register<IconBehavior>(IconIDs.COMPONENT))
            {
                Assert.Equal(IconIDs.COMPONENT, icons.Get<IconBehavior>());
                Assert.Equal(IconIDs.COMPONENT, icons.Get(behaviorID));
                Assert.Throws<InvalidOperationException>(() => icons.Register<IconBehavior>(IconIDs.OBJECT));
                Assert.Equal(IconIDs.COMPONENT, icons.Get(behaviorID));
            }
            Assert.Null(icons.Get(behaviorID));
            Assert.Throws<InvalidOperationException>(() => icons.Register<GameObject>(IconIDs.COMPONENT));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
