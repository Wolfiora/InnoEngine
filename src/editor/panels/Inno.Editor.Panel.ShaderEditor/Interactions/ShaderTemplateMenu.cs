using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorMenuSource("panel/asset.file-browser")]
internal sealed class ShaderTemplateMenu(ShaderGraphDefinitions definitions) : EditorMenuSource
{
    /// <summary>
    /// Builds a validated result from the current immutable input snapshot.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <param name="builder">
    /// The builder consumed by build; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public override void Build(
        EditorMenuContext context,
        EditorMenuBuilder builder
    ) {
        builder.AddGroup("Create/Rendering", order: 200, separatorBefore: true);
        builder.AddGroup("Create/Rendering/Shaders", order: 0);
        foreach (ShaderGraphTemplateInfo template in definitions.templates.templates)
        {
            builder.Add(
                "Create/Rendering/Shaders/" + template.displayName,
                ShaderActionIDs.C_CREATE_ASSET,
                argument: new AssetCreationRequest { directory = context.target as string ?? string.Empty, template = template.id },
                order: 0
            );
        }
    }
}
