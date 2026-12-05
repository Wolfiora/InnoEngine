using System;
using System.Collections.Generic;
using Xunit;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ProjectSettingActionsUseRuntimeDefinitionsWithoutDrawersAndRejectPartialCandidates()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out ProjectSettingsEditor? settings));
        var id = new ProjectSettingID("tests.host.settings");
        Assert.DoesNotContain(settings!.definitions, definition => definition.settingID == id);
        HostSettingValue value = Assert.IsType<HostSettingValue>(settings.Get(id));
        value.number = 42;
        ProjectSettingsEdit edit = Capture(value);
        EditorActionRequest request = host.interactions.CreateRequest(SettingsActionIDs.C_APPLY_PROJECT, edit);
        value.number = 99;
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal(42, Current());
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(request).status);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(0, Current());
        Assert.True(host.interactions.history.Redo().succeeded);
        Assert.Equal(42, Current());
        ProjectSettingsEdit damaged = Capture(value);
        damaged.values["tests.unavailable.settings"] = [1, 2, 3];
        int undoCount = host.interactions.GetHistory().undoCount;
        Assert.False(host.interactions.Execute(host.interactions.CreateRequest(SettingsActionIDs.C_APPLY_PROJECT, damaged)).succeeded);
        Assert.Equal(42, Current());
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        using (EditorActionClient client = host.interactions.CreateClient())
        {
            Guid operation = client.BeginEdit("Stage project configuration").operationID;
            Assert.True(
                client.Update(
                    operation,
                    host.interactions.CreateRequest(SettingsActionIDs.C_APPLY_PROJECT, Capture(value))
                ).succeeded
            );
            Assert.Equal(99, Current());
            Assert.True(client.Cancel(operation).succeeded);
        }
        Assert.Equal(42, Current());
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        ProjectSettingsEdit reset = settings.CaptureEdit(
            new Dictionary<ProjectSettingID, ISerializable>(),
            new HashSet<ProjectSettingID> { id },
            settings.ownerID,
            settings.revision
        );
        Assert.True(host.interactions.Execute(host.interactions.CreateRequest(SettingsActionIDs.C_APPLY_PROJECT, reset)).succeeded);
        Assert.Equal(0, Current());
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(42, Current());

        int Current() => Assert.IsType<HostSettingValue>(settings.Get(id)).number;

        ProjectSettingsEdit Capture(HostSettingValue candidate)
            => settings.CaptureEdit(
                new Dictionary<ProjectSettingID, ISerializable> { [id] = candidate },
                null,
                settings.ownerID,
                settings.revision
            );
    }
}
