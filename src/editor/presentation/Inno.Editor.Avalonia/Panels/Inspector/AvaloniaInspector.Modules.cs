using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Assets;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private readonly AvaloniaEditorModules m_modules;

    internal string? lockedModule => m_selectionLock.target?.module;

    private bool TryRefreshModule(object? selected)
    {
        if (selected is not string selection || !selection.StartsWith(ModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal))
        {
            return false;
        }

        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();

        IReadOnlyList<EditorModuleInfo> rows = m_modules.Read();
        if (rows.FirstOrDefault(item => m_modules.KeyFor(item) == selection) is not { } row)
        {
            ShowEmptyInspector();
            return true;
        }

        string id = row.id;
        m_inspectorHeader.Content = CreateInspectorTitleHeader(EditorIcon.Create(EditorIcon.INSPECTOR), row.name, id);
        var content = new StackPanel { Classes = { "inspector-fields" } };
        m_inspectorProperties.Children.Add(content);
        AddField("Type", row.typeName);
        AddField("Assembly", row.assembly);
        AddField("Source", row.source);
        AddField("Status", row.status);
        AddField("Lifetime", row.lifetime);
        if (!row.isModule) return true;
        AddField("Start order", row.position == 0 ? "—" : row.position.ToString());
        AddLinks("Dependencies", rows.Where(other => other.isModule && row.dependencies.Contains(other.id)));
        AddLinks("Dependents", rows.Where(other => other.isModule && other.dependencies.Contains(id)));
        if (m_modules.runtimeView || row.status != "Started"
            || !m_interactions.TryGetModule(out EditorModuleConfiguration? configuration)
            || configuration is null || m_interactions.FindModule(id) is not { } module
        ) {
            return true;
        }
        content.Children.Add(InspectorLabel("Configuration"));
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
            string title = GetDeclaredInspectorTitle(moduleType, field.name) ?? m_editorDisplayNames.Nicify(field.name);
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

        void AddField(
            string label,
            string value
        ) => content.Children.Add(CreateInspectorPropertyRow(label, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }));

        void AddLinks(
            string label,
            IEnumerable<EditorModuleInfo> targets
        ) {
            var links = new WrapPanel();
            foreach (EditorModuleInfo targetRow in targets)
            {
                string key = m_modules.KeyFor(targetRow);
                var link = new Button { Content = targetRow.id };
                link.Click += (
                    _,
                    _
                ) => m_enqueue(() =>
                {
                    if (lockedModule is not null) ResetSelectionLock();
                    m_modules.Navigate(key);
                    m_requestRefresh();
                });
                links.Children.Add(link);
            }
            if (links.Children.Count == 0)
            {
                AddField(label, "None");
            }
            else
            {
                content.Children.Add(CreateInspectorPropertyRow(label, links));
            }
        }
    }

    private IReadOnlyList<AssetReferenceChoice> ReadModuleReferenceChoices(string contract)
        => m_interactions.TryGetModule(out EditorModuleConfiguration? configuration) && configuration is not null
           ? configuration.GetReferenceChoices(contract)
           : [];
}
