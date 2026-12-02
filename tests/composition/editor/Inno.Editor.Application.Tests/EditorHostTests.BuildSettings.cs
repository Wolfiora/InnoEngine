using System;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Build;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Editor.Exporting;
using Inno.Editor.Interactions;
using Inno.Runtime;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void BuildDefaultsUseFeatureActionsWithoutAnExportPipelineOrWindow()
    {
        BuildSettings defaults = BuildSettings.CreateDefault("Test", string.Empty, new BuildTargetID("tests-build-settings"));
        EngineHost? engine = null;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(value => engine = value),
            (
                product,
                _
            ) => [new BuildSettingsStore(
                Path.Combine(product.project.projectDirectory, SettingsFileNames.C_BUILD),
                product.engine.serialization,
                defaults
            )]
        );
        Assert.True(host.interactions.TryGetModule(out BuildSettingsEdits? edits));
        BuildSettingsEdit edit = edits!.Capture();
        edit.value.gameProductName = "Changed";
        EditorActionRequest request = host.interactions.CreateRequest(BuildSettingsActionIDs.C_APPLY, edit);
        edit.value.gameProductName = "Uncaptured";
        Assert.True(host.interactions.Execute(request).succeeded);
        Assert.Equal("Changed", edits.Capture().value.gameProductName);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal("Test", edits.Capture().value.gameProductName);
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.Equal("Changed", edits.Capture().value.gameProductName);

        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Change defaults").operationID;
        edit = edits.Capture();
        edit.value.gameWindowWidth = 800;
        Assert.True(client.Update(operation, host.interactions.CreateRequest(BuildSettingsActionIDs.C_APPLY, edit)).succeeded);
        Assert.True(client.Cancel(operation).succeeded);
        Assert.Equal(defaults.gameWindowWidth, edits.Capture().value.gameWindowWidth);

        edit = edits.Capture();
        edit.value.gameWindowWidth = 0;
        Assert.False(host.interactions.Execute(host.interactions.CreateRequest(BuildSettingsActionIDs.C_APPLY, edit)).succeeded);
        Assert.Equal(defaults.gameWindowWidth, edits.Capture().value.gameWindowWidth);
        edit = edits.Capture();
        edit.value.gameWindowWidth = 640;
        Assert.Equal(
            EditorActionStatus.Canceled,
            host.interactions.Execute(
                host.interactions.CreateRequest(BuildSettingsActionIDs.C_APPLY, edit),
                new CancellationToken(true)
            ).status
        );
        Assert.Equal(defaults.gameWindowWidth, edits.Capture().value.gameWindowWidth);
        BuildSettings changed = edits.Capture().value;
        changed.gameProductName = "External";
        new BuildSettingsStore(
            Path.Combine(m_project, SettingsFileNames.C_BUILD),
            engine!.serialization,
            defaults
        ).Save(changed);
        Assert.Equal(
            EditorActionStatus.Conflict,
            host.interactions.Execute(host.interactions.CreateRequest(BuildSettingsActionIDs.C_APPLY, edit)).status
        );
        Assert.Equal("External", edits.Capture().value.gameProductName);
    }

    [Fact]
    public void MissingProductBuildDefaultsDoNotInventATarget()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.False(host.interactions.TryGetModule(out BuildSettingsEdits? _));
    }
}
