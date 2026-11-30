using System.Linq;
using System.Text.Json;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public void EventsReturnCompletedActionsAfterACursorWithKindFiltersAndGaps()
    {
        using EditorHost host = Open();
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        long start = host.interactions.eventJournal.latestCursor;
        Assert.Equal("Succeeded", dispatcher.Dispatch(Request("execute") with { action = "scene/create-scene" }).status);

        EditorAutomationResponse actions = dispatcher.Dispatch(
            Request("events") with { after = start, kinds = [EditorEventKinds.C_ACTION] }
        );
        Assert.Equal("Succeeded", actions.status);
        JsonElement page = actions.data!.Value;
        JsonElement created = Assert.Single(page.GetProperty("events").EnumerateArray());
        Assert.Equal("scene/create-scene", created.GetProperty("name").GetString());
        Assert.Equal("Succeeded", created.GetProperty("status").GetString());
        long cursor = created.GetProperty("cursor").GetInt64();
        Assert.Equal(cursor, page.GetProperty("nextCursor").GetInt64());
        Assert.False(page.GetProperty("gap").GetBoolean());

        JsonElement drained = dispatcher.Dispatch(Request("events") with { after = cursor }).data!.Value;
        Assert.Equal(0, drained.GetProperty("events").GetArrayLength());
        Assert.False(drained.GetProperty("gap").GetBoolean());
        JsonElement filtered = dispatcher.Dispatch(
            Request("events") with { after = start, kinds = [EditorEventKinds.C_PLAY_MODE] }
        ).data!.Value;
        Assert.Equal(0, filtered.GetProperty("events").GetArrayLength());
        Assert.True(filtered.GetProperty("nextCursor").GetInt64() >= cursor);

        for (int i = 0; i < 4100; i++)
        {
            host.interactions.eventJournal.Append("tests", "probe", "Recorded");
        }
        EditorEventPage overflowed = host.interactions.eventJournal.Read(start, [], 10);
        Assert.True(overflowed.gap);
        Assert.Equal(10, overflowed.events.Count);
        Assert.True(overflowed.events.Zip(overflowed.events.Skip(1)).All(static pair => pair.First.cursor < pair.Second.cursor));
        Assert.Equal(overflowed.events[^1].cursor, overflowed.nextCursor);
        Assert.Equal("InvalidArguments", dispatcher.Dispatch(Request("events") with { count = 0 }).status);
        Assert.Equal("InvalidArguments", dispatcher.Dispatch(Request("events") with { kinds = [" "] }).status);
    }
}
