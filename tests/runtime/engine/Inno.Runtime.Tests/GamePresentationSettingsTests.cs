using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Runtime;

namespace Inno.Runtime.Tests;

public sealed class GamePresentationSettingsTests
{
    [Fact]
    public void DefaultPresentationCentersCompleteSixteenByNineFrame()
    {
        var settings = new GamePresentationSettings();

        GamePresentationViewport viewport = settings.CalculateViewport(1000, 1000);

        Assert.Equal(new GamePresentationViewport(0, 219, 1000, 562), viewport);
    }

    [Fact]
    public void StretchPresentationUsesCompleteAvailableSurface()
    {
        var settings = new GamePresentationSettings
        {
            preserveAspectRatio = false,
            referenceWidth = 4,
            referenceHeight = 3
        };

        GamePresentationViewport viewport = settings.CalculateViewport(1000, 400);

        Assert.Equal(new GamePresentationViewport(0, 0, 1000, 400), viewport);
    }

    [Fact]
    public void PresentationRejectsInvalidReferenceResolution()
    {
        var settings = new GamePresentationSettings { referenceWidth = 0 };

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.CalculateViewport(1000, 1000));
    }

    [Fact]
    public void PresentationAndSimulationUseIndependentProjectSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "InnoGamePresentationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using EngineHost host = new EngineHostBuilder()
                .UseMetadataSources(
                    new DotNetAssemblyCatalogSource(typeof(GamePresentationSettingsTests).Assembly),
                    new ReflectionTypeCatalogSource(),
                    new ReflectionSerializationMetadataSource()
                )
                .Build();
            using var settings = new ProjectSettingsStore(
                new FileByteDocumentStore(Path.GetFullPath(Path.Combine(directory, "Settings.Project.inno"))),
                host.types,
                host.serialization,
                new ProjectID("tests.runtime"),
                SerializationContext.empty
            );
            settings.RebuildCurrent();

            GamePresentationSettings presentation = settings.Get<GamePresentationSettings>(
                GamePresentationSettings.settingID
            );

            GameTimeSettings timing = settings.Get<GameTimeSettings>(GameTimeSettings.settingID);
            timing.targetFrameRate = 120;
            timing.fixedFrameRate = 50;
            settings.ApplyProjectOverrides(new Dictionary<ProjectSettingID, ISerializable>
            {
                [GameTimeSettings.settingID] = timing
            });
            using RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
            {
                kind = RuntimeSessionKind.Play,
                projectSettings = settings
            });
            using IDisposable scope = session.EnterExecutionScope();
            for (int index = 0; index < 120; index++)
            {
                session.Tick(1f / timing.targetFrameRate);
            }

            Assert.Equal(120, Time.frameCount);
            Assert.Equal(0.02f, Time.fixedDeltaTime);
            Assert.Equal(1f, Time.fixedTime, 4);
            Assert.True(presentation.preserveAspectRatio);
            Assert.Equal(1280, presentation.referenceWidth);
            Assert.Equal(720, presentation.referenceHeight);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
