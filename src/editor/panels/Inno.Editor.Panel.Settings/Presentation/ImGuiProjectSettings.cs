using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Settings;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Layers;

namespace Inno.Editor.Panel.Settings;

internal sealed class ImGuiProjectSettings
{
    private readonly ProjectIdentitySettingsEditor m_identity = new();
    private readonly GamePresentationSetting m_presentation = new();
    private readonly GameTagsSetting m_tags = new();
    private readonly GameLayersSetting m_layers = new();

    internal void Draw(
        ProjectSettingEditor definition,
        ISerializable value
    ) {
        switch (definition.path, value)
        {
            case ("Project/Identity/Project ID", ProjectIdentitySettings identity):
                m_identity.Draw(identity);
                break;
            case ("Project/Player/Presentation", GamePresentationSettings presentation):
                m_presentation.Draw(presentation);
                break;
            case ("Project/Scene/Tags", GameTagCatalog tags):
                m_tags.Draw(tags);
                break;
            case ("Project/Scene/Layers", GameLayerCatalog layers):
                m_layers.Draw(layers);
                break;
            default:
                _ = definition.Draw(value);
                break;
        }
    }
}
