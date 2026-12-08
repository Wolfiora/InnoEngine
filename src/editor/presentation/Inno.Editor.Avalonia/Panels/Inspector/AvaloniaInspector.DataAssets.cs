using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

using LayoutOrientation = Avalonia.Layout.Orientation;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    internal bool TryRefreshDataAsset(Func<DragEventArgs, AssetPath?> resolveDrag)
    {
        object? selected = m_interactions.selection.selectedTarget;
        AssetPath path = selected switch
        {
            AssetFileEntry { isDirectory: false } file => file.assetPath,
            AssetObject asset => asset.assetPath,
            _ => default
        };
        if (!path.isValid || !Path.GetExtension(path.localPath).Equals(".iasset", StringComparison.OrdinalIgnoreCase)
            || AssetScopeRules.ReadPathScope(path) == AssetDeploymentScope.Tests
            || !m_interactions.TryGetModule(out DataAssetDocuments? documents) || documents is null
        ) {
            return false;
        }

        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();
        try
        {
            Guid assetID = documents.Open(path);
            DataAssetInspection data = documents.Inspect(assetID);
            RenderDataAsset(documents, assetID, data, resolveDrag);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            m_inspectorProperties.Children.Add(InspectorLabel(error.Message));
        }
        return true;
    }

    private void RenderDataAsset(
        DataAssetDocuments documents,
        Guid assetID,
        DataAssetInspection data,
        Func<DragEventArgs, AssetPath?> resolveDrag
    ) {
        var content = new StackPanel { Margin = new Thickness(8), Spacing = 5 };
        m_inspectorProperties.Children.Add(content);
        AssetPath path = data.path;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        header.Children.Add(CreateTrackedIcon(icons => icons.GetAssetIcon(path), IconIDs.FILE));
        TextBlock title = InspectorLabel(Path.GetFileName(path.localPath));
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        content.Children.Add(header);
        if (!data.readOnly)
        {
            var actions = new StackPanel { Orientation = LayoutOrientation.Horizontal, Spacing = 5 };
            var save = new Button { Content = "Save" };
            var revert = new Button { Content = "Revert" };
            save.Click += (
                _,
                _
            ) => ExecuteDataAssetRequest(m_interactions.CreateRequest(EditorDocumentActionIDs.SAVE, data.documentID));
            revert.Click += (
                _,
                _
            ) => ExecuteDataAssetRequest(
                m_interactions.CreateRequest(EditorDocumentActionIDs.REVERT, new[] { data.documentID })
            );
            actions.Children.Add(save);
            actions.Children.Add(revert);
            content.Children.Add(actions);
        }
        if (data.error.Length > 0)
        {
            content.Children.Add(InspectorLabel(data.error));
        }
        foreach (DataAssetProperty property in data.properties)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 5 };
            row.Children.Add(InspectorLabel(property.name));
            Control field;
            if (property.json is not { } json || property.contracts.Count == 0)
            {
                field = InspectorLabel("Unavailable");
                ToolTip.SetTip(field, property.error);
            }
            else if (data.readOnly || !property.canWrite)
            {
                field = InspectorLabel(json);
            }
            else
            {
                Dictionary<string, EditorActionValueContract> contracts = property.contracts.ToDictionary(item => item.contract);
                field = CreateDataField(
                    property.name,
                    JsonNode.Parse(json),
                    property.contracts[0],
                    contracts,
                    contract => documents.GetReferenceChoices(data.path, contract),
                    resolveDrag,
                    value => ExecuteDataAssetRequest(
                        m_interactions.CreateRequest(
                            AssetActionIDs.EDIT_DATA_PROPERTY,
                            new DataAssetPropertyEdit
                            {
                                assetID = assetID,
                                revision = data.revision,
                                property = property.name,
                                json = value?.ToJsonString() ?? "null"
                            }
                        )
                    )
                );
            }
            Grid.SetColumn(field, 1);
            row.Children.Add(field);
            content.Children.Add(row);
        }
    }

    private void ExecuteDataAssetRequest(EditorActionRequest request)
        => m_enqueue(() =>
        {
            m_execute(request, null);
            m_requestRefresh();
        });

    private static Control CreateDataField(
        string label,
        JsonNode? value,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<(AssetPath path, string token)>> references,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        Action<JsonNode?> commit
    ) {
        if (schema.kind == EditorActionValueKind.Nullable)
        {
            EditorActionValueContract underlying = contracts[schema.elementContract];
            if (value is null && underlying.kind == EditorActionValueKind.Object)
            {
                var initialize = new Button { Content = "Set Value" };
                AutomationProperties.SetName(initialize, $"Set {label}");
                initialize.Click += (
                    _,
                    _
                ) => commit(new JsonObject());
                return initialize;
            }

            Control field = CreateDataField(label, value, underlying, contracts, references, resolveDrag, commit);
            if (value is null)
            {
                return field;
            }
            var clear = new Button { Content = "Clear" };
            AutomationProperties.SetName(clear, $"Clear {label}");
            clear.Click += (
                _,
                _
            ) => commit(null);
            var nullableField = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            nullableField.Children.Add(field);
            Grid.SetColumn(clear, 1);
            nullableField.Children.Add(clear);
            return nullableField;
        }
        switch (schema.kind)
        {
            case EditorActionValueKind.Boolean:
                var toggle = new CheckBox { IsChecked = value?.GetValue<bool>() };
                AutomationProperties.SetName(toggle, label);
                toggle.IsCheckedChanged += (
                    _,
                    _
                ) => commit(JsonValue.Create(toggle.IsChecked == true));
                return toggle;
            case EditorActionValueKind.Enum:
                string[] options = schema.names.ToArray();
                ComboBox choice = CreateInspectorChoice(options, Array.IndexOf(options, value?.GetValue<string>()), label);
                choice.SelectionChanged += (
                    _,
                    _
                ) =>
                {
                    if (choice.SelectedItem is string selected)
                    {
                        commit(JsonValue.Create(selected));
                    }
                };
                return choice;
            case EditorActionValueKind.Reference:
                return CreateDataReference(label, value?.GetValue<string>(), references(schema.contract), resolveDrag, commit);
            case EditorActionValueKind.Object when value is JsonObject fields:
                var children = new StackPanel { Spacing = 3 };
                foreach (EditorActionValueMember member in schema.members)
                {
                    if (!fields.TryGetPropertyValue(member.name, out JsonNode? node))
                    {
                        continue;
                    }
                    children.Children.Add(InspectorLabel(member.name));
                    children.Children.Add(
                        member.canDecode && member.canEncode
                        ? CreateDataField(member.name, node, contracts[member.contract], contracts, references, resolveDrag, next =>
                        {
                            JsonObject replacement = (JsonObject)fields.DeepClone();
                            foreach (EditorActionValueMember readOnly in schema.members.Where(item => !item.canDecode))
                            {
                                replacement.Remove(readOnly.name);
                            }
                            replacement[member.name] = next;
                            commit(replacement);
                        })
                        : InspectorLabel(node?.ToJsonString() ?? "null")
                    );
                }
                return children;
            case EditorActionValueKind.Sequence:
                return CreateDataSequence(
                    value as JsonArray ?? [],
                    contracts[schema.elementContract],
                    contracts,
                    references,
                    resolveDrag,
                    commit
                );
            case EditorActionValueKind.Map:
                return CreateDataMap(value, schema, contracts, references, resolveDrag, commit);
            default:
                return CreateDataText(label, value, schema.kind is EditorActionValueKind.Text or EditorActionValueKind.Guid, commit);
        }
    }

    private static Control CreateDataMap(
        JsonNode? value,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<(AssetPath path, string token)>> references,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        Action<JsonNode?> commit
    ) {
        EditorActionValueContract key = contracts[schema.keyContract];
        EditorActionValueContract item = contracts[schema.elementContract];
        bool named = key.kind == EditorActionValueKind.Text && key.contract.EndsWith("/System.String", StringComparison.Ordinal);
        JsonArray entries = value as JsonArray ?? new JsonArray();
        if (value is JsonObject fields)
        {
            foreach ((string name, JsonNode? node) in fields)
            {
                entries.Add(new JsonObject { ["key"] = name, ["value"] = node?.DeepClone() });
            }
        }
        // The shared codec accepts key/value entries for every map, including string-keyed maps.
        return CreateDataRows(entries, EditRow, CreateEntry, commit, allowNull: false);

        Control EditRow(
            string label,
            JsonNode? node,
            Action<JsonNode?> submit
        ) {
            var row = new StackPanel { Spacing = 3 };
            row.Children.Add(
                CreateDataField(label + " key", node!["key"], key, contracts, references, resolveDrag, next =>
                    submit(new JsonObject { ["key"] = next, ["value"] = node["value"]?.DeepClone() }))
            );
            row.Children.Add(
                CreateDataField(label + " value", node["value"], item, contracts, references, resolveDrag, next =>
                    submit(new JsonObject { ["key"] = node["key"]?.DeepClone(), ["value"] = next }))
            );
            return row;
        }

        JsonNode? CreateEntry()
        {
            JsonNode? candidate = CreateDefault(key, contracts);
            if (named || key.kind == EditorActionValueKind.Integer)
            {
                for (int index = 0; ; index++)
                {
                    candidate = named ? JsonValue.Create($"Key {index + 1}") : JsonValue.Create(index);
                    if (!entries.Any(entry => JsonNode.DeepEquals(entry!["key"], candidate)))
                    {
                        break;
                    }
                }
            }
            else if (key.kind == EditorActionValueKind.Boolean && entries.Any(entry => JsonNode.DeepEquals(entry!["key"], candidate)))
            {
                candidate = JsonValue.Create(true);
            }
            if (entries.Any(entry => JsonNode.DeepEquals(entry!["key"], candidate)))
            {
                return null;
            }
            return new JsonObject { ["key"] = candidate, ["value"] = CreateDefault(item, contracts) };
        }
    }

    private static Control CreateDataSequence(
        JsonArray values,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<(AssetPath path, string token)>> references,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        Action<JsonNode?> commit
    ) => CreateDataRows(
        values,
        (
            label,
            node,
            submit
        ) => CreateDataField(label, node, schema, contracts, references, resolveDrag, submit),
        () => CreateDefault(schema, contracts),
        commit
    );

    private static Control CreateDataRows(
        JsonArray values,
        Func<string, JsonNode?, Action<JsonNode?>, Control> draw,
        Func<JsonNode?> create,
        Action<JsonNode?> commit,
        bool allowNull = true
    ) {
        var rows = new StackPanel { Spacing = 3 };
        for (int index = 0; index < values.Count; index++)
        {
            int capturedIndex = index;
            string label = $"Item {index + 1}";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            row.Children.Add(
                draw(label, values[index], value =>
                {
                    JsonArray replacement = (JsonArray)values.DeepClone();
                    replacement[capturedIndex] = value;
                    commit(replacement);
                })
            );
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {label}");
            Grid.SetColumn(remove, 1);
            remove.Click += (
                _,
                _
            ) =>
            {
                JsonArray replacement = (JsonArray)values.DeepClone();
                replacement.RemoveAt(capturedIndex);
                commit(replacement);
            };
            row.Children.Add(remove);
            rows.Children.Add(row);
        }
        JsonNode? initial = create();
        var add = new Button { Content = "Add Item", IsEnabled = allowNull || initial is not null };
        add.Click += (
            _,
            _
        ) =>
        {
            JsonArray replacement = (JsonArray)values.DeepClone();
            replacement.Add(initial?.DeepClone());
            commit(replacement);
        };
        rows.Children.Add(add);
        return rows;
    }

    private static JsonNode? CreateDefault(
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        int depth = 0
    ) => depth > 16 ? null : schema.kind switch
    {
        EditorActionValueKind.Boolean => JsonValue.Create(false),
        EditorActionValueKind.Integer or EditorActionValueKind.Number => JsonValue.Create(0),
        EditorActionValueKind.Guid => JsonValue.Create(Guid.Empty.ToString()),
        EditorActionValueKind.Text or EditorActionValueKind.Binary => JsonValue.Create(string.Empty),
        EditorActionValueKind.Enum => JsonValue.Create(schema.names.FirstOrDefault()),
        EditorActionValueKind.Object => new JsonObject(
            schema.members.Where(member => member.canDecode && member.canEncode)
                .Select(member => KeyValuePair.Create(member.name, CreateDefault(contracts[member.contract], contracts, depth + 1)))
        ),
        EditorActionValueKind.Sequence or EditorActionValueKind.Map => new JsonArray(),
        _ => null
    };

    private static Control CreateDataReference(
        string label,
        string? token,
        IReadOnlyList<(AssetPath path, string token)> choices,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        Action<JsonNode?> commit
    ) {
        string[] names = ["None", .. choices.Select(item => item.path.ToString())];
        int index = token is null ? 0 : Array.FindIndex(choices.ToArray(), choice => choice.token == token) + 1;
        ComboBox picker = CreateInspectorChoice(names, index == 0 && token is not null ? -1 : index, label);
        picker.PlaceholderText = "Unavailable";
        picker.SelectionChanged += (
            _,
            _
        ) =>
        {
            int selected = picker.SelectedIndex;
            if (selected >= 0)
            {
                commit(selected == 0 ? null : JsonValue.Create(choices[selected - 1].token));
            }
        };
        DragDrop.SetAllowDrop(picker, true);
        DragDrop.AddDragOverHandler(picker, (
            _,
            args
        ) =>
        {
            AssetPath? dropped = resolveDrag(args);
            args.DragEffects = choices.Any(choice => choice.path == dropped) ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        });
        DragDrop.AddDropHandler(picker, (
            _,
            args
        ) =>
        {
            AssetPath? dropped = resolveDrag(args);
            string? reference = choices.FirstOrDefault(choice => choice.path == dropped).token;
            if (reference is not null)
            {
                commit(JsonValue.Create(reference));
            }
            args.Handled = true;
        });
        return picker;
    }

    private static Control CreateDataText(
        string label,
        JsonNode? value,
        bool text,
        Action<JsonNode?> commit
    ) {
        string original = text ? value?.GetValue<string>() ?? string.Empty : value?.ToJsonString() ?? "null";
        var input = new TextBox { Text = original };
        AutomationProperties.SetName(input, label);
        void Submit()
        {
            string candidate = input.Text ?? string.Empty;
            if (candidate == original)
            {
                return;
            }
            try
            {
                JsonNode? parsed = text ? JsonValue.Create(candidate) : JsonNode.Parse(candidate);
                original = candidate;
                commit(parsed);
            }
            catch (JsonException error)
            {
                ToolTip.SetTip(input, error.Message);
            }
        }
        input.LostFocus += (
            _,
            _
        ) => Submit();
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                Submit();
                args.Handled = true;
            }
        };
        return input;
    }
}
