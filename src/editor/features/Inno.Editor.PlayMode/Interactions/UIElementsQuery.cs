using System;
using System.Text.Json;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;
using Inno.UI;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    "ui/elements",
    description = "Reads a Play session or preview by ID. Bounds are in UI viewport pixels and parent indices are absolute."
)]
internal sealed class UIElementsQuery(
    EditorPlayModeModule play,
    EditorPreviewModule previews
) : EditorAsyncQuery<Guid, UIElementSnapshot[]>
{
    /// <inheritdoc/>
    protected override async Task<UIElementSnapshot[]> CaptureAsync(EditorQueryContext<Guid> context)
    {
        Guid id = context.argument;
        string? json;
        if (id != Guid.Empty && play.world is { } world && world.active?.sessionID == id)
        {
            json = await world.ReadPageAsync(ScriptExecutionPage.UIElements, context.offset, context.count).ConfigureAwait(false);
        }
        else
        {
            var (session, worker) = previews.GetSession(id);
            if (worker is null)
            {
                return session.modules.TryGet(out IUIInspection? inspection)
                       && inspection.ReadElements(context.offset, context.count) is { } elements
                       ? elements
                       : throw Unavailable();
            }
            json = await worker.ReadPageAsync(ScriptExecutionPage.UIElements, context.offset, context.count).ConfigureAwait(false);
        }
        return json is null ? throw Unavailable() : JsonSerializer.Deserialize<UIElementSnapshot[]>(json)!;
    }

    private static InvalidOperationException Unavailable()
        => new("UI inspection is unavailable for this world or the requested page exceeds the transport limit.");
}
