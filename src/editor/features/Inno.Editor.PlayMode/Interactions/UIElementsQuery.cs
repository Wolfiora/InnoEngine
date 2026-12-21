using System;
using System.Text.Json;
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
) : EditorQuery<Guid, UIElementSnapshot[]>
{
    /// <inheritdoc/>
    protected override UIElementSnapshot[] Capture(EditorQueryContext<Guid> context)
    {
        Guid id = context.argument;
        string? json;
        if (id != Guid.Empty && play.world is { } world && world.active?.sessionID == id)
        {
            json = world.ReadPage(ScriptExecutionPage.UIElements, context.offset, context.count);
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
            json = worker.ReadPage(ScriptExecutionPage.UIElements, context.offset, context.count);
        }
        return json is null ? throw Unavailable() : JsonSerializer.Deserialize<UIElementSnapshot[]>(json)!;
    }

    private static InvalidOperationException Unavailable()
        => new("UI inspection is unavailable for this world or the requested page exceeds the transport limit.");
}
