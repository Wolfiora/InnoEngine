using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[EditorInspector(typeof(MaterialAsset))]
internal sealed class MaterialInspector : EditorInspector
{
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

        string? token = candidate.shader is { } shader
                        && documents.assets.TryGetInfo(shader.identity.persistentID, out AssetInfo? info)
                        && info is not null
                        ? $"asset/{info.persistentID:D}/{info.stableAssetTypeID:D}"
                        : null;
        content.AddAssetReference<ShaderAsset>(
            "Shader (changing resets shader overrides)",
            token,
            value =>
            {
                if (value is null || value == token)
                {
                    return;
                }
                string[] parts = value.Split('/');
                if (parts.Length != 3 || parts[0] != "asset"
                    || !Guid.TryParse(parts[1], out Guid id) || !Guid.TryParse(parts[2], out Guid type)
                ) {
                    return;
                }
                IAssetReferenceResolver assets = documents.assets.ForScope(AssetScopeRules.ReadPathScope(path));
                if (assets.Resolve(id, type, string.Empty, typeof(ShaderAsset), "$editor") is ShaderAsset next
                    && next.definition is not null
                ) {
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

        void Edit(Action<MaterialAsset> change)
        {
            change(candidate);
            var edit = new AssetDraftEdit { entries = [documents.CaptureAssignment(target.assetID, candidate, revision)] };
            _ = context.actions.Execute(context.actions.CreateRequest(MaterialActionIDs.EDIT_DRAFT, edit));
        }
    }
}
