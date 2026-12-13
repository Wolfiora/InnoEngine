using System;
using System.IO;
using Xunit;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Extensibility.Catalogs;
using Inno.Extensibility.Types;
using Inno.Runtime;

namespace Inno.Runtime.Tests;

public sealed class StaticProjectSettingsTests
{
    private static readonly ProjectSettingID SETTING_ID = new("tests.static-setting");

    [Fact]
    public void ReopeningTheSameSettingsDocumentCreatesANewOwnerAndRejectsStaleScopes()
    {
        string directory = CreateDirectory();
        try
        {
            using EngineHost host = CreateHost(directory, static () => new Setting(17));
            var document = new FileByteDocumentStore(Path.Combine(directory, "Settings.Project.inno"));
            using ProjectSettingsStore first = Open();
            using IDisposable previous = first.EnterExecutionScope();
            Guid owner = Settings.ownerID;
            first.SetProjectOverride(SETTING_ID, new Setting(42), []);
            first.Dispose();
            Assert.Throws<ObjectDisposedException>(() => Settings.ownerID);
            Assert.Throws<ObjectDisposedException>(() => ProjectSettingsExecutionContext.EnterScope(first));

            using ProjectSettingsStore reopened = Open();
            using (reopened.EnterExecutionScope())
            {
                Assert.NotEqual(owner, Settings.ownerID);
                Assert.Equal(42, Settings.Get<Setting>(SETTING_ID).value);
            }
            Assert.Throws<ObjectDisposedException>(() => Settings.revision);
            previous.Dispose();
            Assert.Throws<InvalidOperationException>(() => Settings.ownerID);

            ProjectSettingsStore Open()
                => new(
                    document,
                    host.types,
                    host.serialization,
                    new ProjectID("tests.static"),
                    SerializationContext.empty
                );
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SettingsUseContributedMetadataAndFactoryWithoutReflectiveDeclarations()
    {
        string directory = CreateDirectory();
        try
        {
            using EngineHost host = CreateHost(directory, static () => new Setting(17));
            using var settings = new ProjectSettings(
                new FileByteDocumentStore(Path.GetFullPath(Path.Combine(directory, "Settings.Project.inno"))),
                host.types,
                host.serialization,
                new ProjectID("tests.static"),
                SerializationContext.empty
            );

            Setting first = settings.Get<Setting>(SETTING_ID);
            Assert.Equal(17, first.value);
            first.value = 42;
            Assert.Equal(17, settings.Get<Setting>(SETTING_ID).value);
            settings.SetProjectOverride(SETTING_ID, first, []);
            Assert.Equal(42, settings.Get<Setting>(SETTING_ID).value);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SettingsRejectMissingFactoriesDuringCandidatePreparation()
    {
        string directory = CreateDirectory();
        try
        {
            using EngineHost host = CreateHost(directory, factory: null);
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
                new ProjectSettings(
                    new FileByteDocumentStore(Path.GetFullPath(Path.Combine(directory, "Settings.Project.inno"))),
                    host.types,
                    host.serialization,
                    new ProjectID("tests.static"),
                    SerializationContext.empty
                ));
            Assert.Contains("factory in the current type catalog", exception.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static EngineHost CreateHost(
        string directory,
        Func<object>? factory
    ) {
        Attribute[] attributes =
        [
            new StableTypeIDAttribute("f506944b-bcfa-48e4-b839-a66b4d8f5887"),
            new ProjectSettingDefinitionAttribute(SETTING_ID.value)
        ];
        var types = new StaticTypeCatalogSource([register => register.Register(
            new TypeCatalogMetadata(typeof(Setting), [], [typeof(ISerializable)], attributes, attributes, []),
            factory
        )]);
        var serialization = new StaticSerializationMetadataSource([
            register => register(
                new SerializationTypeMetadata(typeof(Setting), [
                    new SerializationMemberMetadata(
                        "value",
                        typeof(int),
                        PropertyVisibility.Show,
                        static value => ((Setting)value).value,
                        static (
                            target,
                            value
                        ) => ((Setting)target).value = (int)value!
                    )
                ], static () => new Setting(17))
            ),
            Inno.Core.Settings.Generated.RuntimeSerializationMetadataCatalog.Register
        ]);
        return new EngineHostBuilder()
            .UseMetadataSources(
                new StaticAssemblyCatalogSource([typeof(Setting).Assembly], [typeof(object).Assembly]),
                types,
                serialization
            )
            .Build();
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "inno-static-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public sealed class Setting(int initialValue) : ISerializable
    {
        public int value { get; set; } = initialValue;
    }
}
