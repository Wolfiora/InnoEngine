using System.Linq;
using System.Text.Json;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

[EditorQuery("settings/editor", description = "Reads effective preferences as a versioned settings/apply-editor argument.")]
internal sealed class EditorSettingsQuery(
    EditorSettings settings,
    EditorContext editor
) : EditorQuery<JsonElement>
{
    /// <inheritdoc/>
    protected override JsonElement Capture(EditorQueryContext context)
    {
        var edit = new EditorSettingsEdit
        {
            revision = settings.revision,
            catalogRevision = settings.catalogRevision
        };
        foreach (EditorSetting definition in settings.definitions.Where(item => item.hasValue).Skip(context.offset).Take(context.count))
        {
            edit.values.Add(definition.path, settings.Get(definition.path));
        }
        string json = new EditorValueCodec().WriteJson(edit, typeof(EditorSettingsEdit), editor.services.Get<SerializationRegistry>());
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
