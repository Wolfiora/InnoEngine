using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Inno.Assets;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private bool TryRefreshModule(object? selected)
    {
        if (selected is not string selection
            || !selection.StartsWith(EditorModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal)
            || !m_interactions.TryGetModule(out EditorModuleConfiguration? configuration)
            || configuration is null
        ) {
            return false;
        }

        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();

        string id = selection[EditorModulesPanel.SELECTION_PREFIX.Length..];
        if (m_interactions.FindModule(id) is not { } module)
        {
            m_inspectorHeader.Content = CreateInspectorTitleHeader(
                EditorIcons.Create(EditorIcons.INSPECTOR),
                id,
                "Editor module is unavailable"
            );
            return true;
        }
        m_inspectorHeader.Content = CreateInspectorTitleHeader(EditorIcons.Create(EditorIcons.INSPECTOR), module.GetType().Name, id);

        var content = new StackPanel { Classes = { "inspector-fields" } };
        m_inspectorProperties.Children.Add(content);
        Type moduleType = module.GetType();
        var target = new EditorInspectorTarget(moduleID: id);
        if (CreateRegisteredInspector(moduleType, target) is { } custom)
        {
            content.Children.Add(custom);
            return true;
        }
        IReadOnlyList<(DataAssetProperty field, string? revision)> fields = configuration.Inspect(id);
        if (fields.Count == 0)
        {
            content.Children.Add(InspectorLabel("No visible configuration fields"));
        }
        foreach ((DataAssetProperty field, string? revision) in fields)
        {
            string title = GetDeclaredInspectorTitle(moduleType, field.name) ?? EditorDisplayNames.Nicify(field.name);
            Control control;
            if (field.json is not { } json || field.contracts.Count == 0)
            {
                control = InspectorLabel("Unavailable");
                ToolTip.SetTip(control, field.error);
            }
            else if (revision is null)
            {
                control = InspectorLabel(json);
            }
            else
            {
                if (CreateRegisteredField(moduleType, target, field.name, json, Submit, title) is { } drawer)
                {
                    content.Children.Add(drawer);
                    continue;
                }
                control = CreateDataField(
                    title,
                    JsonNode.Parse(json),
                    field.contracts[0],
                    field.contracts.ToDictionary(item => item.contract),
                    contract => ReadModuleReferenceChoices(contract),
                    m_resolveAssetDrag,
                    value => Submit(value?.ToJsonString() ?? "null")
                );

                void Submit(string value)
                    => ExecuteDataAssetRequest(
                        m_interactions.CreateRequest(
                            EditorModulePropertyEdit.ACTION,
                            new EditorModulePropertyEdit
                            {
                                module = id,
                                property = field.name,
                                revision = revision,
                                json = value
                            }
                        )
                    );
            }
            content.Children.Add(CreateInspectorPropertyRow(title, control));
        }
        return true;
    }

    private IReadOnlyList<(AssetPath path, string token)> ReadModuleReferenceChoices(string contract)
        => m_interactions.TryGetModule(out EditorModuleConfiguration? configuration) && configuration is not null
           ? configuration.GetReferenceChoices(contract)
           : [];
}
