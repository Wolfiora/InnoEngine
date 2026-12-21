using System.IO;
using Xunit;
using Inno.Build;
using Inno.Core.Input;
using Inno.Editor.Core;
using Inno.Editor.Exporting;
using Inno.Editor.Interactions;
using Inno.Testing.Build;

namespace Inno.Editor.Exporting.Tests;

public sealed class ExportWorkflowTests : BuildPipelineFixture
{
    [Fact]
    public void ExportPresentationKeepsUnknownProgressAndRejectsStaleCancellation()
    {
        BuildSettings defaults = BuildSettings.CreateDefault("Test Game", "Scenes/Startup.iscene", new BuildTargetID("macos-arm64"));
        var settings = new BuildSettingsStore(
            Path.Combine(m_projectRoot, "Settings.Build.inno"),
            m_engine.serialization,
            defaults
        );
        m_engine.modules.Register("Tests.ExportProgress", [typeof(EditorExportService).Assembly]);
        var context = new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Ctrl"));
        using var runtime = new EditorInteractionRuntime(
            context,
            m_engine.types,
            m_engine.logs,
            [m_pipeline, settings, m_settings, m_engine.serialization, new EditorReloadCoordinator()],
            moduleIDs: [
                "exporting",
                "export.windows",
                "build-settings"
            ]
        );
        runtime.Start();
        Assert.True(runtime.interactions.TryGetModule<EditorExportService>(out EditorExportService? exports));
        IEditorInteractionHost interactions = runtime.interactions;
        EditorActionDescriptor action = Assert.Single(interactions.Describe("export/game"));
        const string REQUEST = """
            {
                "target": "macos-arm64",
                "productName": "Test Game",
                "startupScene": "Scenes/Startup.iscene",
                "outputDirectory": "ProgressOutput"
            }
            """;
        EditorActionResult started = interactions.Execute(new EditorActionRequest(action.action, action.argumentContract, REQUEST));
        Assert.True(started.succeeded, started.message);
        EditorExportProgress observed = Assert.IsType<EditorExportProgress>(
            interactions.CaptureQuery(new EditorQueryRequest("export/status")).value
        );
        Assert.Null(observed.fraction);
        Assert.True(observed.isBusy);
        Assert.False(interactions.Execute(interactions.CreateRequest("export/cancel", observed.operationID - 1)).succeeded);
        Assert.False(exports!.progress.cancellationRequested);
        Assert.True(interactions.Execute(interactions.CreateRequest("export/cancel", observed.operationID)).succeeded);
        Assert.True(exports.progress.cancellationRequested);
        Assert.False(observed.cancellationRequested);
        exports.Stop(context);
        Assert.False(exports.progress.isBusy);
    }
}
