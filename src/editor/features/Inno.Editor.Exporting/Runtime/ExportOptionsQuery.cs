using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorQuery("export/options", description = "Lists available game targets and supported deployment IDs.")]
internal sealed class ExportOptionsQuery(EditorExportService exports) : EditorQuery<ExportOption[]>
{
    /// <inheritdoc/>
    protected override ExportOption[] Capture(EditorQueryContext context)
        => exports.availableGameTargets.Select(target => new ExportOption(
            target.value,
            exports.GetGameTargetDisplayName(target),
            exports.GetManagedDeployments(target).Select(deployment => deployment.value).ToArray()
        )).ToArray();
}

internal sealed record ExportOption(
    string target,
    string label,
    string[] deployments
);
