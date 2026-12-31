using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Input;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    internal static Control CreateDataText(
        string label,
        JsonNode? value,
        bool text,
        Action<JsonNode?> commit,
        EditorActionValueKind? numberKind = null,
        TextBlock? valueLabel = null
    ) {
        string original = text ? value?.GetValue<string>() ?? string.Empty : value?.ToJsonString() ?? "null";
        ScrubbableNumberInput? numeric = numberKind is { } kind ? new ScrubbableNumberInput(kind, null, null) : null;
        TextBox input = numeric ?? new TextBox();
        input.Classes.Add("inspector-input");
        input.Text = original;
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
                if (numberKind is not null && (parsed?.GetValueKind() != JsonValueKind.Number
                    || !double.TryParse(parsed.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                    || !double.IsFinite(number)
                    || numberKind == EditorActionValueKind.Integer
                       && !System.Numerics.BigInteger.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                ) {
                    SetValidation(numberKind == EditorActionValueKind.Integer ? "Enter a whole number." : "Enter a finite number.");
                    return;
                }
                commit(parsed);
                original = candidate;
                SetValidation(null);
            }
            catch (JsonException)
            {
                SetValidation("Enter a valid value.");
            }
            catch (ArgumentException invalid)
            {
                SetValidation(invalid.Message);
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
        var field = new StackPanel { Spacing = 2, Children = { input, validation } };
        if (numeric is null)
        {
            return field;
        }
        numeric.finishScrub = cancel =>
        {
            if (cancel)
            {
                numeric.Text = original;
            }
            else
            {
                Dispatcher.UIThread.Post(Submit);
            }
        };
        if (valueLabel is not null)
        {
            numeric.ConfigureLabel(valueLabel);
            return field;
        }
        return AvaloniaInspectorControls.CreatePropertyRow(label, field, configureLabel: numeric.ConfigureLabel);
    }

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
            || m_assetScopeRules.ReadPathScope(path) == AssetDeploymentScope.Tests
            || !m_interactions.TryGetModule(out DataAssetDocuments? documents) || documents is null
            || !documents.Supports(path)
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
            if (documents.HasEditor(path))
            {
                m_inspectorHeader.Content = CreateInspectorAssetHeader(path, "Data Asset");
                m_inspectorProperties.Children.Add(
                    new AvaloniaAssetEditor(
                        (
                            input,
                            token
                        ) => documents.PresentAsync(assetID, input, token),
                        documents.ReadImage,
                        m_resolveAssetDrag,
                        () => documents.GetRevision(assetID)
                    ) { groupHeadings = true }
                );
                SetInspectorHeaderActions(CreateDataAssetActions(documents.GetDocumentID(assetID)));
                return true;
            }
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
        TryAddAudioMixer(data.path, data.assetType);
        if (!data.readOnly)
        {
            if (data.assetType == typeof(InputActionProfile))
            {
                AddInputProfileFields(content, documents, assetID, data.revision);
            }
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
            string title = GetDeclaredInspectorTitle(data.assetType, property.name) ?? m_editorDisplayNames.Nicify(property.name);
            Control field;
            if (property.json is not { } json || property.contracts.Count == 0)
            {
                field = InspectorLabel("Unavailable");
                ToolTip.SetTip(field, property.error);
            }
            else if ((data.readOnly || !property.canWrite) && !property.contracts.Any(contract => IsCollection(contract.kind)))
            {
                field = new TextBlock { Text = json, TextWrapping = TextWrapping.Wrap };
            }
            else
            {
                Dictionary<string, EditorActionValueContract> contracts = property.contracts.ToDictionary(item => item.contract);
                bool canEdit = !data.readOnly && property.canWrite;
                if (canEdit && CreateRegisteredField(data.assetType, target, property.name, json, Submit, title) is { } drawer)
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
                    value => Submit(value?.ToJsonString() ?? "null"),
                    canEdit: canEdit,
                    view: new CollectionFieldView(
                        $"asset/{target.assetID:N}/{InspectorCollectionOrder.Fingerprint(property.name)}",
                        property.captured?.mapKeyCaptions
                    )
                );

                void Submit(string value)
                {
                    if (!canEdit)
                    {
                        return;
                    }
                    ExecuteDataAssetRequest(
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
        Action<JsonNode?> commit,
        string? captionMember = null,
        bool canEdit = true,
        CollectionFieldView view = default,
        TextBlock? valueLabel = null
    ) {
        if (schema.kind == EditorActionValueKind.Nullable)
        {
            EditorActionValueContract underlying = contracts[schema.elementContract];
            if (value is null && underlying.kind == EditorActionValueKind.Object)
            {
                var initialize = new Button { Content = "Set Value", IsEnabled = canEdit };
                AutomationProperties.SetName(initialize, $"Set {label}");
                initialize.Click += (
                    _,
                    _
                ) => commit(new JsonObject());
                return initialize;
            }

            Control field = CreateDataField(
                label,
                value,
                underlying,
                contracts,
                references,
                resolveDrag,
                commit,
                captionMember,
                canEdit,
                view,
                valueLabel
            );
            if (value is null)
            {
                return field;
            }
            var clear = new Button { Content = "Clear", IsEnabled = canEdit };
            AutomationProperties.SetName(clear, $"Clear {label}");
            clear.Click += (
                _,
                _
            ) => commit(null);
            if (field is AvaloniaInspectorControls.IInspectorPropertyHeader property)
            {
                property.propertySection.AddHeaderAction(clear);
                return field;
            }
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
                if (!canEdit)
                {
                    return new TextBlock
                    {
                        Text = ReadAssetLabel(value?.GetValue<string>()),
                        TextWrapping = TextWrapping.Wrap
                    };
                }
                ComboBox picker = new AvaloniaFormFields(resolveDrag).SelectAssetReference(
                    label,
                    value?.GetValue<string>(),
                    () => references(schema.contract),
                    token => commit(JsonValue.Create(token))
                );
                picker.Classes.Add("inspector-input");
                return picker;
            case EditorActionValueKind.Object when value is JsonObject fields:
                if (schema.contract == COLOR_CONTRACT && TryReadInspectorColor(JsonSerializer.SerializeToElement(fields), out Color color))
                {
                    return CreateInspectorColor(label, color, false, commit);
                }
                var children = new StackPanel { Classes = { "inspector-fields", "inspector-property-children" } };
                foreach (EditorActionValueMember member in schema.members)
                {
                    if (member.name == captionMember || !fields.TryGetPropertyValue(member.name, out JsonNode? node))
                    {
                        continue;
                    }
                    string memberTitle = m_editorDisplayNames.Nicify(member.name);
                    Control child = InspectorLabel(node?.ToJsonString() ?? "null");
                    if (member.canDecode && member.canEncode)
                    {
                        EditorActionValueContract memberSchema = contracts[member.contract];
                        child = CreateDataField(
                            memberTitle,
                            node,
                            memberSchema,
                            contracts,
                            references,
                            resolveDrag,
                            next =>
                            {
                                JsonObject replacement = (JsonObject)fields.DeepClone();
                                foreach (EditorActionValueMember readOnly in schema.members.Where(item => !item.canDecode))
                                {
                                    replacement.Remove(readOnly.name);
                                }
                                replacement[member.name] = next;
                                commit(replacement);
                                fields = replacement;
                            },
                            canEdit: canEdit,
                            view: view.Child(m_editorValueCodec, member.name)
                        );
                        if (!canEdit && child is not AvaloniaInspectorControls.IInspectorPropertyHeader)
                        {
                            child.IsEnabled = false;
                        }
                    }
                    children.Children.Add(CreateInspectorPropertyRow(memberTitle, child));
                }
                return AvaloniaInspectorControls.CreateInspectorSection(label, children, fullWidth: false, propertyHeader: true);
            case EditorActionValueKind.Sequence:
            case EditorActionValueKind.Set:
                return CreateDataSequence(
                    label,
                    value as JsonArray ?? [],
                    contracts[schema.elementContract],
                    contracts,
                    references,
                    resolveDrag,
                    commit,
                    set: schema.kind == EditorActionValueKind.Set,
                    canEdit: canEdit,
                    view: view
                );
            case EditorActionValueKind.Map:
                return CreateDataMap(label, value, schema, contracts, references, resolveDrag, commit, canEdit, view);
            case EditorActionValueKind.Opaque:
                Control unavailable = InspectorLabel("Unavailable");
                ToolTip.SetTip(unavailable, schema.reason);
                return unavailable;
            case EditorActionValueKind.Integer:
            case EditorActionValueKind.Number:
                return CreateDataText(label, value, false, commit, schema.kind, valueLabel);
            default:
                return CreateDataText(label, value, schema.kind is EditorActionValueKind.Text or EditorActionValueKind.Guid, commit);
        }
    }

    private Control CreateDataMap(
        string title,
        JsonNode? value,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<AssetReferenceChoice>> references,
        Func<DragEventArgs, Guid?> resolveDrag,
        Action<JsonNode?> commit,
        bool canEdit,
        CollectionFieldView view
    ) {
        EditorActionValueContract key = contracts[schema.keyContract];
        EditorActionValueContract item = contracts[schema.elementContract];
        if (key.kind == EditorActionValueKind.Opaque)
        {
            return InspectorLabel("Unavailable");
        }
        bool named = key.contract.EndsWith("/System.String", StringComparison.Ordinal);
        JsonNode?[] entries = value is JsonObject fields
                              ? fields.Select(pair => (JsonNode?)new JsonObject
                              {
                                  ["key"] = pair.Key,
                                  ["value"] = pair.Value?.DeepClone()
                              }).ToArray()
                              : value is JsonArray array ? array.ToArray() : [];
        JsonNode?[] visible = entries.Where(CanShow).ToArray();
        JsonNode?[] hidden = entries.Except<JsonNode?>(visible, ReferenceEqualityComparer.Instance).ToArray();
        return new InspectorListEditor<JsonNode?>(
            title,
            visible,
            (
                _,
                label,
                node,
                submit
            ) => DrawValue(label, node!, submit),
            CreateEntry,
            items => commit(new JsonArray(items.Concat(hidden).Select(node => node?.DeepClone()).ToArray())),
            canEdit: canEdit,
            canAdd: static node => node is not null,
            validate: Validate,
            getName: Caption,
            rename: named ? Rename : null,
            displayOrder: view.path is { } path ? new InspectorCollectionOrder(collectionOrders, path) : null,
            identity: Identity,
            useEmptyName: true
        );

        bool CanShow(JsonNode? node)
            => node is JsonObject entry && Caption(entry) is not null && CanDraw(item, entry["value"], contracts);

        string Identity(JsonNode? node) => InspectorCollectionOrder.Fingerprint(node?["key"]?.ToJsonString() ?? "null");

        string? Caption(JsonNode? node)
        {
            if (node?["key"] is not { } encoded)
            {
                return null;
            }
            if (named)
            {
                return encoded.GetValue<string>();
            }
            string id = m_editorValueCodec.InspectionChildPath(view.snapshotPath ?? string.Empty, encoded.ToJsonString());
            if (view.captions?.TryGetValue(id, out string? caption) == true)
            {
                return caption;
            }
            return key.kind switch
            {
                EditorActionValueKind.Boolean => encoded.GetValue<bool>().ToString(),
                EditorActionValueKind.Reference => ReadAssetLabel(encoded.GetValue<string>()),
                EditorActionValueKind.Integer or EditorActionValueKind.Number => encoded.ToJsonString(),
                EditorActionValueKind.Enum or EditorActionValueKind.Text or EditorActionValueKind.Guid => encoded.GetValue<string>(),
                _ => null
            };
        }

        Control DrawValue(
            TextBlock label,
            JsonNode node,
            Action<JsonNode?> submit
        ) => CreateDataField(
            label.Text!,
            node["value"],
            item,
            contracts,
            references,
            resolveDrag,
            next => submit(new JsonObject { ["key"] = node["key"]?.DeepClone(), ["value"] = next }),
            canEdit: canEdit,
            view: view.Child(m_editorValueCodec, named ? node["key"]!.GetValue<string>() : node["key"]!.ToJsonString()),
            valueLabel: label
        );

        JsonNode? Rename(
            JsonNode? node,
            string name
        ) => new JsonObject { ["key"] = name, ["value"] = node?["value"]?.DeepClone() };

        string? Validate(
            IReadOnlyList<JsonNode?> current,
            int index,
            JsonNode? candidate
        ) {
            for (int other = 0; other < current.Count; other++)
            {
                if (other != index && SameKey(current[other]))
                {
                    return "Dictionary keys must be unique.";
                }
            }
            return hidden.Any(SameKey) ? "Dictionary keys must be unique." : null;

            bool SameKey(JsonNode? entry) => JsonNode.DeepEquals(entry?["key"], candidate?["key"]);
        }

        JsonNode? CreateEntry(IReadOnlyList<JsonNode?> current)
        {
            JsonNode? initial = CreateDefault(item, contracts);
            if (!CanDraw(item, initial, contracts))
            {
                return null;
            }
            for (int index = 0; index <= current.Count + hidden.Length; index++)
            {
                JsonNode? candidate = key.kind switch
                {
                    EditorActionValueKind.Text when named => JsonValue.Create($"Key {index + 1}"),
                    EditorActionValueKind.Integer or EditorActionValueKind.Number => JsonValue.Create(index),
                    EditorActionValueKind.Boolean when index < 2 => JsonValue.Create(index == 1),
                    EditorActionValueKind.Enum when index < key.names.Count => JsonValue.Create(key.names[index]),
                    EditorActionValueKind.Guid => JsonValue.Create(Guid.NewGuid().ToString()),
                    _ => null
                };
                if (candidate is null)
                {
                    return null;
                }
                var entry = new JsonObject { ["key"] = candidate, ["value"] = initial?.DeepClone() };
                if (Validate(current, current.Count, entry) is null)
                {
                    return entry;
                }
            }
            return null;
        }
    }

    private Control CreateDataSequence(
        string title,
        JsonArray values,
        EditorActionValueContract schema,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts,
        Func<string, IReadOnlyList<AssetReferenceChoice>> references,
        Func<DragEventArgs, Guid?> resolveDrag,
        Action<JsonNode?> commit,
        bool set,
        bool canEdit = true,
        CollectionFieldView view = default
    ) {
        EditorActionValueContract item = schema.kind == EditorActionValueKind.Nullable ? contracts[schema.elementContract] : schema;
        EditorActionValueMember? nameMember = item.kind == EditorActionValueKind.Object
                                              ? FindNameMember("name") ?? FindNameMember("property")
                                              : null;
        bool canEditItems = canEdit && values.All(node => CanDraw(schema, node, contracts));
        return new InspectorListEditor<JsonNode?>(
            title,
            values,
            (
                index,
                label,
                node,
                submit
            ) => (
                 CanDraw(schema, node, contracts)
                 ? CreateDataField(
                     label.Text!,
                     node,
                     schema,
                     contracts,
                     references,
                     resolveDrag,
                     submit,
                     nameMember?.name,
                     canEditItems,
                     view.Child(m_editorValueCodec, index.ToString(CultureInfo.InvariantCulture), set ? Identity(node) : null),
                     valueLabel: label
                 )
                 : InspectorLabel("Unavailable")
            ),
            CreateItem,
            items => commit(new JsonArray(items.Select(node => node?.DeepClone()).ToArray())),
            canEdit: canEditItems,
            canAdd: node => (!set || node is not null) && CanDraw(schema, node, contracts),
            validate: set ? Validate : null,
            getName: nameMember is null ? null : GetName,
            rename: nameMember is { canDecode: true } ? Rename : null,
            displayOrder: set && view.path is { } path ? new InspectorCollectionOrder(collectionOrders, path) : null,
            identity: Identity
        );

        string Identity(JsonNode? node)
            => InspectorCollectionOrder.Fingerprint(GetName(node) is { Length: > 0 } name ? name : node?.ToJsonString() ?? "null");

        EditorActionValueMember? FindNameMember(string key)
            => item.members.FirstOrDefault(
                member => (
                    member.canEncode && string.Equals(member.name, key, StringComparison.OrdinalIgnoreCase)
                    && member.contract.EndsWith("/System.String", StringComparison.Ordinal)
                )
            );

        string? GetName(JsonNode? node)
            => nameMember is not null && node is JsonObject record
               ? record[nameMember.name] is JsonValue name && name.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty
               : null;

        JsonNode? Rename(
            JsonNode? node,
            string name
        ) {
            JsonObject replacement = (JsonObject)(node?.DeepClone() ?? CreateDefault(item, contracts)!);
            foreach (EditorActionValueMember member in item.members.Where(member => !member.canDecode))
            {
                replacement.Remove(member.name);
            }
            replacement[nameMember!.name] = name;
            return replacement;
        }

        string? Validate(
            IReadOnlyList<JsonNode?> current,
            int index,
            JsonNode? candidate
        ) {
            string? name = GetName(candidate);
            for (int other = 0; other < current.Count; other++)
            {
                if (other == index)
                {
                    continue;
                }
                if (JsonNode.DeepEquals(current[other], candidate) || !string.IsNullOrWhiteSpace(name) && GetName(current[other]) == name)
                {
                    return "Set items must have unique names and values.";
                }
            }
            return null;
        }

        JsonNode? CreateItem(IReadOnlyList<JsonNode?> current)
        {
            if (!set)
            {
                return CreateDefault(schema, contracts);
            }
            JsonNode? value = CreateDefault(item, contracts);
            if (Validate(current, current.Count, value) is null && value is not null)
            {
                return value;
            }
            for (int index = 0; index <= current.Count; index++)
            {
                JsonNode? candidate = item.kind switch
                {
                    EditorActionValueKind.Object when nameMember is { canDecode: true } => Rename(value, $"Item {index + 1}"),
                    EditorActionValueKind.Text when item.contract.EndsWith("/System.String", StringComparison.Ordinal)
                        => JsonValue.Create($"Item {index + 1}"),
                    EditorActionValueKind.Integer or EditorActionValueKind.Number => JsonValue.Create(index + 1),
                    EditorActionValueKind.Boolean when index == 0 => JsonValue.Create(true),
                    EditorActionValueKind.Enum when index < item.names.Count => JsonValue.Create(item.names[index]),
                    _ => null
                };
                if (candidate is null || Validate(current, current.Count, candidate) is null)
                {
                    return candidate;
                }
            }
            return null;
        }
    }

    private string ReadAssetLabel(string? token)
    {
        if (token is null)
        {
            return "None";
        }
        if (token.StartsWith("runtime-asset/", StringComparison.Ordinal))
        {
            return "Runtime-only asset";
        }
        string[] parts = token.Split('/');
        if (parts.Length != 3 || parts[0] != "asset" || !Guid.TryParseExact(parts[1], "D", out Guid id)
            || !Guid.TryParseExact(parts[2], "D", out Guid type)
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
        ) {
            return token;
        }
        if (assets.pipeline.GetChildInfo(id) is { } child && child.stableTypeID == type)
        {
            return $"{child.sourcePath} › {child.presentation.displayName}";
        }
        return assets.pipeline.TryGetInfo(id, out AssetInfo? info) && info?.stableAssetTypeID == type
               ? info.assetPath.ToString()
               : $"Missing asset ({id:D})";
    }

    private static bool IsCollection(EditorActionValueKind kind)
        => kind is EditorActionValueKind.Sequence or EditorActionValueKind.Set or EditorActionValueKind.Map;

    private static bool CanDraw(
        EditorActionValueContract schema,
        JsonNode? value,
        IReadOnlyDictionary<string, EditorActionValueContract> contracts
    ) => schema.kind switch
    {
        EditorActionValueKind.Opaque => false,
        EditorActionValueKind.Nullable => value is null || CanDraw(contracts[schema.elementContract], value, contracts),
        EditorActionValueKind.Object => value is JsonObject fields && schema.members.Any(
            member => (
                member.canEncode && fields.TryGetPropertyValue(member.name, out JsonNode? node)
                && CanDraw(contracts[member.contract], node, contracts)
            )
        ),
        _ => true
    };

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
        EditorActionValueKind.Sequence or EditorActionValueKind.Set or EditorActionValueKind.Map => new JsonArray(),
        _ => null
    };

    private readonly record struct CollectionFieldView(
        string? path,
        IReadOnlyDictionary<string, string?>? captions,
        string? snapshotPath = null
    ) {
        internal CollectionFieldView Child(
            EditorValueCodec codec,
            string key,
            string? displayKey = null
        ) => new(
            path is null ? null : path + "/" + InspectorCollectionOrder.Fingerprint(displayKey ?? key),
            captions,
            codec.InspectionChildPath(snapshotPath ?? string.Empty, key)
        );
    }
}
