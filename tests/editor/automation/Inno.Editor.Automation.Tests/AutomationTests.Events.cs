using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public void EventsReturnCompletedActionsAfterACursorWithKindFiltersAndGaps()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        long start = host.interactions.eventJournal.latestCursor;
        Assert.Equal("Succeeded", dispatcher.Dispatch(Request("execute") with { action = "scene/create-scene" }).status);

        EditorAutomationResponse actions = dispatcher.Dispatch(
            Request("events") with { after = start, kinds = [EditorEventKinds.ACTION] }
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
            Request("events") with { after = start, kinds = [EditorEventKinds.PLAY_MODE] }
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

    [Fact]
    public void DeferredActionCompletionIsJournaledOnceOnlyWhenSuccessful()
    {
        using var resources = new LifetimeScope();
        var completion = new AutomationDeferredCompletion();
        EditorInteractionRuntime host = StartInteractions(resources, OpenProduct(resources), completion);
        int ownerThread = Environment.CurrentManagedThreadId;
        int observed = 0;
        using EventHub hub = host.interactions.events.CreateHub();
        using IDisposable listener = hub.Listen<EditorActionCompletedEvent>(
            _ =>
            {
                Assert.Equal(ownerThread, Environment.CurrentManagedThreadId);
                observed++;
            }
        );

        long successCursor = host.interactions.eventJournal.latestCursor;
        EditorActionResult pending = BeginDeferredAction(host, completion);
        Task.Run(() => completion.Complete(EditorActionResult.Success())).GetAwaiter().GetResult();
        Assert.True(pending.completion!.GetAwaiter().GetResult().succeeded);
        Assert.Equal(0, observed);
        host.Update(default);
        host.Flush();
        Assert.Equal(1, observed);
        host.Update(default);
        host.Flush();
        Assert.Equal(1, observed);
        EditorEventRecord completed = Assert.Single(
            host.interactions.eventJournal.Read(successCursor, [EditorEventKinds.ACTION], 10).events
        );
        Assert.Equal("tests/automation-deferred-completion", completed.name);
        Assert.Equal("Succeeded", completed.status);

        long failedCursor = host.interactions.eventJournal.latestCursor;
        EditorActionResult failed = BeginDeferredAction(host, completion);
        completion.Complete(EditorActionResult.Failure(EditorActionStatus.Conflict, "A newer edit changed the value."));
        EditorActionResult conflict = failed.completion!.GetAwaiter().GetResult();
        Assert.Equal(EditorActionStatus.Conflict, conflict.status);
        Assert.NotNull(conflict.diagnostic);
        host.Update(default);
        host.Flush();
        Assert.Contains(host.interactions.GetDiagnostics(), entry => entry.diagnostic.id == conflict.diagnostic.id);
        Assert.Empty(host.interactions.eventJournal.Read(failedCursor, [EditorEventKinds.ACTION], 10).events);

        long canceledCursor = host.interactions.eventJournal.latestCursor;
        EditorActionResult canceled = BeginDeferredAction(host, completion);
        completion.Complete(EditorActionResult.Failure(EditorActionStatus.Canceled, "Deferred cancellation."));
        Assert.Equal(EditorActionStatus.Canceled, canceled.completion!.GetAwaiter().GetResult().status);
        host.Update(default);
        host.Flush();
        Assert.Empty(host.interactions.eventJournal.Read(canceledCursor, [EditorEventKinds.ACTION], 10).events);
        Assert.Equal(1, observed);

        long faultedCursor = host.interactions.eventJournal.latestCursor;
        EditorActionResult faulted = BeginDeferredAction(host, completion);
        completion.Fail(new InvalidOperationException("Deferred task failure."));
        EditorActionResult fault = faulted.completion!.GetAwaiter().GetResult();
        Assert.Equal(EditorActionStatus.Failed, fault.status);
        Assert.Equal("Deferred task failure.", fault.message);
        host.Update(default);
        host.Flush();
        Assert.NotNull(fault.diagnostic);
        Assert.Contains(host.interactions.GetDiagnostics(), entry => entry.diagnostic.id == fault.diagnostic.id);
        Assert.Empty(host.interactions.eventJournal.Read(faultedCursor, [EditorEventKinds.ACTION], 10).events);
        Assert.Equal(1, observed);
    }

    private static EditorActionResult BeginDeferredAction(
        EditorInteractionRuntime host,
        AutomationDeferredCompletion completion
    ) {
        completion.Begin();
        EditorActionResult result = host.interactions.Execute(
            new EditorActionRequest("tests/automation-deferred-completion")
        );
        Assert.Equal(EditorActionStatus.Running, result.status);
        Assert.NotNull(result.completion);
        return result;
    }
}
