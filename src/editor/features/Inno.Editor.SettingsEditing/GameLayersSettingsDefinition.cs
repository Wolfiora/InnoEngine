using Inno.Core.Settings;
using Inno.Editor.Settings;
using Inno.Scene.Layers;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Scene/Layers")]
internal sealed class GameLayersSettingsDefinition : ProjectSettingEditor<GameLayerCatalog>
{
    /// <inheritdoc/>
    public override string section => "Definitions";

    /// <inheritdoc/>
    public override string description
        => "Define layer names and slots. Stable IDs are generated as projectId.name and are never authored manually.";
}
