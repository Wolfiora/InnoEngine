using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private bool TryRefreshDataAsset(
        object? selected,
        int count
    ) {
        AssetPath path = selected switch
        {
            AssetFileEntry { isDirectory: false } file => file.assetPath,
            AssetObject asset => asset.assetPath,
            _ => default
        };
        if (count != 1 || !path.isValid
            || !Path.GetExtension(path.localPath).Equals(".iasset", StringComparison.OrdinalIgnoreCase)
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
            RenderDataAsset(documents, assetID, data);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            m_inspectorHeader.Content = CreateInspectorAssetHeader(path, "Data Asset");
            m_inspectorProperties.Children.Add(InspectorLabel(error.Message));
        }
        return true;
    }

    private void RenderDataAsset(
        DataAssetDocuments documents,
        Guid assetID,
        DataAssetInspection data
    ) {
        m_inspectorHeader.Content = CreateInspectorAssetHeader(data.path, data.readOnly ? "Data Asset (Read-only)" : "Data Asset");
        var content = new StackPanel { Classes = { "inspector-fields" } };
        m_inspectorProperties.Children.Add(AvaloniaInspectorControls.CreateInspectorSection("Properties", content));
        if (data.error.Length > 0)
        {
            content.Children.Add(new TextBlock
            {
                Classes = { "inspector-validation" },
                Text = data.error,
                TextWrapping = TextWrapping.Wrap
            });
        }
        var target = new EditorInspectorTarget(
            assetPath: data.path,
            documentID: data.documentID,
            assetID: assetID,
            revision: data.revision
        );
        if (!data.readOnly && CreateRegisteredInspector(data.assetType, target) is { } custom)
        {
            content.Children.Add(custom);
        }
        else
        {
            AddDataAssetFields(content, documents, data, target);
        }
        if (!data.readOnly)
        {
            SetInspectorHeaderActions(CreateDataAssetActions(data.documentID));
        }
    }

    private void AddDataAssetFields(
        StackPanel content,
        DataAssetDocuments documents,
        DataAssetInspection data,
        EditorInspectorTarget target
    ) {
        foreach (DataAssetProperty property in data.properties)
        {
            string title = GetDeclaredInspectorTitle(data.assetType, property.name) ?? EditorDisplayNames.Nicify(property.name);
            Control field;
            if (property.json is not { } json || property.contracts.Count == 0)
            {
                field = InspectorLabel("Unavailable");
                ToolTip.SetTip(field, property.error);
            }
            else if (data.readOnly || !property.canWrite)
            {
                field = new TextBlock { Text = json, TextWrapping = TextWrapping.Wrap };
            }
            else
            {
                Dictionary<string, EditorActionValueContract> contracts = property.contracts.ToDictionary(item => item.contract);
                if (CreateRegisteredField(data.assetType, target, property.name, json, Submit, title) is { } drawer)
                {
                    content.Children.Add(drawer);
                    continue;
                }
                field = CreateDataField(
                    title,
                    JsonNode.Parse(json),
                    property.contracts[0],
                    contracts,
                    contract => documents.GetReferenceChoices(data.path, contract),
                    m_resolveAssetDrag,
                    value => Submit(value?.ToJsonString() ?? "null")
                );

                void Submit(string value)
                    => ExecuteDataAssetRequest(
                        m_interactions.CreateRequest(
                            AssetActionIDs.EDIT_DATA_PROPERTY,
                            new DataAssetPropertyEdit
                            {
                                assetID = target.assetID,
                                revision = data.revision,
                                property = property.name,
                                json = value
                            }
                        )
                    );
            }
            content.Children.Add(CreateInspectorPropertyRow(title, field));
        }
    }

    private Control CreateDataAssetActions(
        Guid documentID,
        bool nativeDocument = false
    ) {
        EditorActionRequest revertRequest = m_interactions.CreateRequest(EditorDocumentActionIDs.REVERT, new[] { documentID });
        EditorActionRequest applyRequest = m_interactions.CreateRequest(EditorDocumentActionIDs.SAVE, documentID);
        var revert = new Button
        {
            Classes = { "inspector-asset-action" },
            Content = "Revert"
        };
        var apply = new Button
        {
            Classes = { "inspector-asset-action" },
            Content = nativeDocument ? "Save" : "Apply"
        };
        bool? wasDirty = null;
        UpdateActions();
        if (nativeDocument)
        {
            m_updateNativeDocumentActions = UpdateActions;
        }
        revert.Click += (
            _,
            _
        ) => ExecuteDataAssetRequest(revertRequest);
        apply.Click += (
            _,
            _
        ) => ExecuteDataAssetRequest(applyRequest);
        return new StackPanel
        {
            Classes = { "inspector-asset-actions" },
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { revert, apply }
        };

        void UpdateActions()
        {
            bool isDirty = m_interactions.documents.documents.Any(document => document.documentID == documentID && document.isDirty);
            if (wasDirty == isDirty)
            {
                return;
            }
            wasDirty = isDirty;
            revert.IsEnabled = isDirty && m_interactions.Query(revertRequest).canExecute;
            apply.IsEnabled = isDirty && m_interactions.Query(applyRequest).canExecute;
        }
    }

    private void ExecuteDataAssetRequest(EditorActionRequest request)
        => m_enqueue(() =>
        {
            m_execute(request, null);
            m_requestRefresh();
        });

    private Control CreateDataField(
        string label,
        JsonNode? value,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<AssetReferenceChoice>> references,
        Func<DragEventArgs, Guid?> resolveDrag,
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
                ComboBox picker = AvaloniaFormFields.SelectAssetReference(
                    label,
                    value?.GetValue<string>(),
                    () => references(schema.contract),
                    resolveDrag,
                    token => commit(JsonValue.Create(token))
                );
                picker.Classes.Add("inspector-input");
                return picker;
            case EditorActionValueKind.Object when value is JsonObject fields:
                if (schema.contract == COLOR_CONTRACT && TryReadInspectorColor(JsonSerializer.SerializeToElement(fields), out Color color))
                {
                    return CreateInspectorColor(label, color, false, commit);
                }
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

    private Control CreateDataMap(
        JsonNode? value,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<AssetReferenceChoice>> references,
        Func<DragEventArgs, Guid?> resolveDrag,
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

    private Control CreateDataSequence(
        JsonArray values,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<AssetReferenceChoice>> references,
        Func<DragEventArgs, Guid?> resolveDrag,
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

    private static Control CreateDataText(
        string label,
        JsonNode? value,
        bool text,
        Action<JsonNode?> commit
    ) {
        string original = text ? value?.GetValue<string>() ?? string.Empty : value?.ToJsonString() ?? "null";
        var input = new TextBox { Classes = { "inspector-input" }, Text = original };
        var validation = new TextBlock
        {
            Classes = { "inspector-validation" },
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(input, label);
        void SetValidation(string? error)
        {
            input.Classes.Set("invalid", error is not null);
            validation.Text = error;
            validation.IsVisible = error is not null;
        }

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
                SetValidation(null);
                commit(parsed);
            }
            catch (JsonException)
            {
                SetValidation("Enter a valid value.");
            }
        }
        input.TextChanged += (
            _,
            _
        ) => SetValidation(null);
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
            else if (args.Key == Key.Escape && input.Text != original)
            {
                input.Text = original;
                SetValidation(null);
                args.Handled = true;
            }
        };
        return new StackPanel { Spacing = 2, Children = { input, validation } };
    }
}
