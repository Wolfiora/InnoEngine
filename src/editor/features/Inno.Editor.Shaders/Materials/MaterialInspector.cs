using System;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[EditorInspector(typeof(MaterialAsset))]
internal sealed class MaterialInspector : EditorInspector
{
    private readonly AssetScopeRules m_assetScopeRules = new();

    /// <inheritdoc/>
    protected override void BuildContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        EditorContext context
    ) {
        MaterialDocuments documents = context.modules.Get<MaterialDocuments>();
        if (target.assetPath is not { } path)
        {
            return;
        }
        if (target.isReadOnly)
        {
            MaterialAsset installed = documents.assets.Load<MaterialAsset>(path);
            content.AddLabel("Shader: " + installed.shader?.name);
            return;
        }

        AssetDraftDocuments<MaterialAsset>.Draft draft = documents.OpenDraft(path);
        MaterialAsset candidate = documents.Read(target.assetID);
        Guid revision = draft.revision;
        if (draft.error.Length > 0)
        {
            content.AddLabel(draft.error);
        }

        string? token = GetToken(candidate.shader);
        content.AddAssetReference<ShaderAsset>(
            "Shader (changing resets shader overrides)",
            token,
            value =>
            {
                if (value is null || value == token)
                {
                    return;
                }
                if (Resolve<ShaderAsset>(value) is { definition: not null } next)
                {
                    Edit(asset =>
                    {
                        asset.shader = next;
                        asset.techniqueId = default;
                        asset.ReplaceProperties([]);
                        foreach (string keyword in asset.keywords)
                        {
                            asset.SetKeyword(keyword, false);
                        }
                    });
                }
            },
            path
        );

        content.AddLabel("Technique: " + (candidate.techniqueId.isValid ? candidate.techniqueId.ToString() : "Automatic"));
        if (candidate.techniqueId.isValid)
        {
            content.AddButton("Use automatic technique", () => Edit(asset => asset.techniqueId = default));
        }
        foreach (ShaderTechniqueDefinition technique in candidate.shader?.definition?.techniques ?? [])
        {
            if (technique.id != candidate.techniqueId)
            {
                content.AddButton("Use " + technique.id, () => Edit(asset => asset.techniqueId = technique.id));
            }
        }

        if (candidate.shader is { definition: { } definition } shader)
        {
            foreach (ShaderPropertyDefinition property in definition.properties)
            {
                if (property.bindingOwner != ShaderPropertyBindingOwner.Material
                    || property.bindingKind != ShaderPropertyBindingKind.SampledTexture
                    || property.type != ShaderPropertyType.Texture2D
                    || !documents.Presentation(shader, property.id, out _).visible
                ) {
                    continue;
                }
                bool overridden = candidate.TryGet(property.id, out MaterialValue assigned);
                MaterialValue current = overridden ? assigned : property.defaultValue;
                content.AddAssetReference<TextureAsset>(property.displayName, GetToken(current.texture), value =>
                {
                    if (value is null)
                    {
                        if (overridden)
                        {
                            Edit(asset => asset.ReplaceProperties(asset.properties.Where(entry => entry.id != property.id)));
                        }
                        return;
                    }
                    if (Resolve<TextureAsset>(value) is { isMissing: false } texture && texture != current.texture)
                    {
                        Edit(asset => asset.Set(
                            property.id,
                            MaterialValue.FromTexture(
                                texture,
                                current.kind == MaterialValueKind.Texture ? current.sampler : null
                            )
                        ));
                    }
                }, path);
            }
        }

        string? GetToken(AssetObject? asset)
            => asset is not null && documents.assets.TryGetInfo(asset.identity.persistentID, out AssetInfo? info)
               && info is not null ? $"asset/{info.persistentID:D}/{info.stableAssetTypeID:D}" : null;

        TAsset? Resolve<TAsset>(string value)
            where TAsset : AssetObject
        {
            string[] parts = value.Split('/');
            if (parts.Length != 3 || parts[0] != "asset"
                || !Guid.TryParse(parts[1], out Guid id) || !Guid.TryParse(parts[2], out Guid type)
            ) {
                return null;
            }
            IAssetReferenceResolver assets = documents.assets.ForScope(m_assetScopeRules.ReadReferenceScope(path));
            return assets.Resolve(id, type, string.Empty, typeof(TAsset), "$editor") as TAsset;
        }

        void Edit(Action<MaterialAsset> change)
        {
            change(candidate);
            var edit = new AssetDraftEdit { entries = [documents.CaptureAssignment(target.assetID, candidate, revision)] };
            _ = context.actions.Execute(context.actions.CreateRequest(MaterialActionIDs.EDIT_DRAFT, edit));
        }
    }
}
