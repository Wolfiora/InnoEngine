using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Rendering;

[EditorQuery("rendering/viewports", description = "Lists submitted Editor viewports, active contributors and output readiness.")]
internal sealed class ViewportStatusQuery(EditorRenderingModule rendering) : EditorQuery<IReadOnlyList<ViewportStatus>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<ViewportStatus> Capture(EditorQueryContext context)
        => rendering.viewports.Skip(context.offset).Take(context.count).ToArray();
}

internal sealed record ViewportStatus(
    string id,
    string state,
    string contributors,
    int width,
    int height,
    string? error,
    ulong? workerGeneration = null,
    ulong? outputGeneration = null,
    ulong? resourceEpoch = null,
    ulong? sequence = null
);
