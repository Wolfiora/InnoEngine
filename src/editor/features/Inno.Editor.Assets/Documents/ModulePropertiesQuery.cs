using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("modules/properties", description = "Reads the editable fields and revisions of one running Editor module.")]
internal sealed class ModulePropertiesQuery(EditorModuleConfiguration configuration) : EditorQuery<string, ModuleProperty[]>
{
    /// <inheritdoc/>
    protected override ModuleProperty[] Capture(EditorQueryContext<string> context)
        => configuration.Inspect(context.argument)
            .Skip(context.offset)
            .Take(context.count)
            .Select(item => new ModuleProperty(item.field.name, item.field.json, item.field.canWrite, item.revision, item.field.error))
            .ToArray();
}

internal sealed record ModuleProperty(
    string property,
    string? json,
    bool canWrite,
    string? revision,
    string error
);
