using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Inno.Core.Mathematics;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private void AddMaterialParameters(EditorInspectorTarget target)
    {
        if (!m_interactions.TryGetModule(out MaterialDocuments? documents) || documents is null)
        {
            return;
        }
        Guid assetID = target.assetID;
        Guid revision = documents.GetRevision(assetID);
        MaterialAsset material = documents.Read(assetID);
        if (material.shader is not { definition: { } definition } shader)
        {
            return;
        }

        Func<bool> isCurrent = TrackInspectorTarget(target);
        var groups = new Dictionary<string, StackPanel>(StringComparer.Ordinal);
        foreach (ShaderPropertyDefinition property in definition.properties)
        {
            if (property.bindingOwner != ShaderPropertyBindingOwner.Material
                || property.bindingKind != ShaderPropertyBindingKind.Uniform
            ) {
                continue;
            }
            string[] components = property.type switch
            {
                ShaderPropertyType.Float => [string.Empty],
                ShaderPropertyType.Vector2 => ["X", "Y"],
                ShaderPropertyType.Vector3 => ["X", "Y", "Z"],
                ShaderPropertyType.Vector4 => ["X", "Y", "Z", "W"],
                ShaderPropertyType.Color => ["R", "G", "B", "A"],
                _ => []
            };
            if (components.Length == 0)
            {
                continue;
            }
            ShaderParameterPresentation presentation = documents.Presentation(shader, property.id, out _);
            if (!presentation.visible)
            {
                continue;
            }
            string group = string.IsNullOrWhiteSpace(presentation.group) ? "Parameters" : presentation.group;
            if (!groups.TryGetValue(group, out StackPanel? fields))
            {
                fields = new StackPanel { Classes = { "inspector-fields" } };
                groups.Add(group, fields);
                m_inspectorProperties.Children.Add(AvaloniaInspectorControls.CreateInspectorSection(group, fields));
            }

            bool overridden = material.TryGet(property.id, out MaterialValue assigned);
            MaterialValue value = overridden ? assigned : property.defaultValue;
            float[] values = [value.vector.x, value.vector.y, value.vector.z, value.vector.w];
            string title = property.type == ShaderPropertyType.Color ? property.displayName + " (linear)" : property.displayName;
            for (int index = 0; index < components.Length; index++)
            {
                int component = index;
                string label = components.Length == 1 ? title : title + " " + components[index];
                JsonValue? initial = float.IsFinite(values[index]) ? JsonValue.Create(values[index]) : null;
                Control input = CreateDataText(label, initial, text: false, candidate =>
                {
                    if (candidate is not JsonValue number || !number.TryGetValue(out float next) || !float.IsFinite(next))
                    {
                        throw new ArgumentException("Enter a finite number.");
                    }
                    if (property.type == ShaderPropertyType.Float && presentation.hasRange
                        && (next < presentation.minimum || next > presentation.maximum)
                    ) {
                        throw new ArgumentException($"Enter a value between {presentation.minimum} and {presentation.maximum}.");
                    }
                    float[] changed = (float[])values.Clone();
                    changed[component] = next;
                    MaterialValue update = property.type switch
                    {
                        ShaderPropertyType.Float => MaterialValue.FromFloat(next),
                        ShaderPropertyType.Color => MaterialValue.FromColor(new Color(changed[0], changed[1], changed[2], changed[3])),
                        _ => MaterialValue.FromVector(new Vector4(changed[0], changed[1], changed[2], changed[3]))
                    };
                    Edit(asset => asset.Set(property.id, update));
                });
                fields.Children.Add(CreateInspectorPropertyRow(label, input, presentation.description));
            }
            if (overridden)
            {
                var reset = new Button { Content = "Reset " + property.displayName };
                reset.Click += (
                    _,
                    _
                ) => Edit(asset => asset.ReplaceProperties(asset.properties.Where(entry => entry.id != property.id)));
                fields.Children.Add(reset);
            }
        }

        void Edit(Action<MaterialAsset> change)
            => m_enqueue(() =>
            {
                if (!isCurrent() || !m_interactions.TryGetModule(out MaterialDocuments? active) || active != documents)
                {
                    return;
                }
                MaterialAsset candidate = documents.Read(assetID);
                change(candidate);
                var edit = new AssetDraftEdit { entries = [documents.CaptureAssignment(assetID, candidate, revision)] };
                m_execute(m_interactions.CreateRequest(MaterialActionIDs.EDIT_DRAFT, edit), null);
                m_requestRefresh();
            });
    }
}
