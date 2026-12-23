using System;
using System.Collections.Frozen;
using System.Text.Json;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery("input/monitor", description = "Reports Play input, evaluated actions and ordered action transitions.")]
internal sealed class InputMonitorQuery(EditorPlayModeModule play) : EditorAsyncQuery<EditorInputMonitor>
{
    /// <inheritdoc/>
    protected override async Task<EditorInputMonitor> CaptureAsync(EditorQueryContext context)
    {
        if (play.world is not { } world || world.active is not { } identity)
        {
            return new EditorInputMonitor(0, [], [], 0f, 0f, [], FrozenDictionary<string, EditorInputActionReading>.Empty, [], []);
        }

        string? json = await world.ReadPageAsync(ScriptExecutionPage.InputMonitor, 0, 1).ConfigureAwait(false);
        if (json is null || world.active != identity)
        {
            throw new InvalidOperationException("The requested Play input frame is no longer available.");
        }

        return JsonSerializer.Deserialize<EditorInputMonitor>(json)
               ?? throw new InvalidOperationException("The Play worker did not return an input snapshot.");
    }
}
