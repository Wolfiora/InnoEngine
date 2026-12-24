using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Mathematics;
using Inno.Editor.Assets;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

using PickerColor = Avalonia.Media.Color;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    internal const string UNDO = "editor/undo";
    internal const string REDO = "editor/redo";

    private const string MIXED_VALUE = "Mixed";

    private readonly Dictionary<(EditorObjectReference target, string property, string axis), TextBox> m_inspectorInputs = [];
    private EditorEditGesture? m_inspectorGesture;
    private bool m_previewingProperty;
    private bool m_syncingInput;
    private EditorActionResult? m_propertyCommit;
    private TextBox? m_inspectorEditInput;

    internal void FinishInspectorEdit(bool cancel = false)
    {
        if (m_inspectorEditInput is { } input)
        {
            SetInspectorError(input, null);
            m_inspectorEditInput = null;
            if (!InvalidatePlayInput(input))
            {
                m_requestRefresh();
            }
        }
        if (m_inspectorGesture is not { } gesture)
        {
            return;
        }
        m_inspectorGesture = null;
        using (gesture)
        {
            if (!gesture.isActive)
            {
                return;
            }
            try
            {
                if (cancel)
                {
                    EditorActionResult result = gesture.Cancel();
                    if (!result.succeeded)
                    {
                        m_reportStatus(result.message);
                    }
                }
                else
                {
                    EditorActionResult result = gesture.Commit();
                    if (result.completion is not null)
                    {
                        m_propertyCommit = result;
                    }
                }
            }
            catch (InvalidOperationException exception)
            {
                m_reportStatus(exception.Message);
            }
        }
    }

    private Control CreatePropertyField(
        EditorObjectReference[] targets,
        ScenePropertySnapshot property,
        string label,
        bool rotation,
        bool editable,
        PropertyField? binding
    ) {
        ScenePropertySnapshot[]? peers = binding?.peers;
        ScenePropertySnapshot? unavailablePeer = peers?.FirstOrDefault(peer => peer.json is null || peer.contracts.Count == 0);
        if (property.json is not { } json || property.contracts.Count == 0 || unavailablePeer is not null)
        {
            var unavailable = new TextBlock { Text = "Unavailable", TextWrapping = TextWrapping.Wrap };
            ToolTip.SetTip(unavailable, unavailablePeer?.unavailableReason ?? property.unavailableReason);
            return unavailable;
        }

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement value = document.RootElement;
        EditorActionValueContract contract = property.contracts[0];
        EditorObjectReference target = targets[0];
        Func<bool>? isDraftCurrent = property.requiresPausedPlay ? TrackPausedPropertyDraft() : null;
        bool Submit(
            TextBox? input,
            string replacement
        ) => ApplyPropertyEdit(
            input,
            targets,
            binding?.property ?? property,
            replacement,
            isCurrent: isDraftCurrent,
            peers: binding?.peers
        );

        bool mixed = peers?.Any(peer => !MatchesJson(value, peer.json!)) == true;
        bool canEdit = editable && !property.inspection.isReadOnly && m_inspectorGeneration != Guid.Empty;
        if (!mixed && property.contracts.Any(item => IsCollection(item.kind)))
        {
            bool canEditCollection = canEdit && peers?.Any(peer => peer.captured?.isComplete == false) != true
                                     && property.captured?.isComplete != false;
            Dictionary<string, EditorActionValueContract> contracts = property.contracts.ToDictionary(item => item.contract);
            return CreateDataField(
                label,
                JsonNode.Parse(json),
                contract,
                contracts,
                GetCollectionReferenceChoices,
                m_resolveAssetDrag,
                next =>
                {
                    if (canEditCollection)
                    {
                        Submit(null, next?.ToJsonString() ?? "null");
                    }
                },
                canEdit: canEditCollection,
                view: new CollectionFieldView(
                    $"scene/{target.persistentID:N}/{InspectorCollectionOrder.Fingerprint(property.inspection.name)}",
                    property.captured?.mapKeyCaptions
                )
            );
        }
        if (contract.contract == COLOR_CONTRACT && TryReadInspectorColor(value, out PickerColor color))
        {
            return CreateInspectorColor(
                label,
                color,
                mixed,
                null,
                canEdit
                ? next =>
                {
                    (string action, object argument) = PropertyChange(targets, property, next.ToJsonString(), null, peers, null);
                    return m_interactions.CreateRequest(action, argument, targets);
                }
                : null,
                binding
            );
        }
        string name = property.inspection.name;
        switch (contract.kind)
        {
            case EditorActionValueKind.Boolean:
                var checkBox = new CheckBox { Classes = { "inspector-toggle" }, IsChecked = mixed ? null : value.GetBoolean() };
                AutomationProperties.SetName(checkBox, label);
                if (mixed)
                {
                    ToolTip.SetTip(checkBox, MIXED_VALUE);
                }
                if (!canEdit)
                {
                    checkBox.IsEnabled = false;
                    if (binding is not null)
                    {
                        binding.update = (
                            next,
                            different,
                            _
                        ) =>
                        {
                            checkBox.IsChecked = different ? null : next.GetBoolean();
                            ToolTip.SetTip(checkBox, different ? MIXED_VALUE : null);
                        };
                    }
                    return checkBox;
                }
                checkBox.IsCheckedChanged += (
                    _,
                    _
                ) => Submit(null, checkBox.IsChecked == true ? "true" : "false");
                return checkBox;
            case EditorActionValueKind.Enum:
                List<string> options = contract.names.ToList();
                string current = value.GetString()!;
                if (!options.Contains(current))
                {
                    options.Insert(0, current);
                }
                ComboBox choice = CreateInspectorChoice(options, mixed ? -1 : options.IndexOf(current), label);
                choice.PlaceholderText = mixed ? MIXED_VALUE : null;
                if (!canEdit)
                {
                    choice.IsEnabled = false;
                    if (binding is not null)
                    {
                        binding.update = (
                            next,
                            different,
                            _
                        ) =>
                        {
                            string option = next.GetString()!;
                            if (!options.Contains(option))
                            {
                                options.Add(option);
                                choice.ItemsSource = options.ToArray();
                            }
                            choice.SelectedIndex = different ? -1 : options.IndexOf(option);
                            choice.PlaceholderText = different ? MIXED_VALUE : null;
                        };
                    }
                    return choice;
                }
                choice.SelectionChanged += (
                    _,
                    _
                ) =>
                {
                    if (choice.SelectedItem is string selected)
                    {
                        Submit(null, JsonSerializer.Serialize(selected));
                    }
                };
                return choice;
            case EditorActionValueKind.Text:
                TextBox textInput = CreateInspectorInput(target, name, string.Empty, label, value.GetString() ?? string.Empty);
                ShowMixedValue(textInput, mixed);
                if (!canEdit)
                {
                    BindReadOnlyInput(textInput, binding);
                    return textInput;
                }
                ConnectInspectorInput(
                    textInput,
                    $"Change {label}",
                    text => Submit(textInput, JsonSerializer.Serialize(text)),
                    submitOnCommit: property.requiresPausedPlay,
                    mixed: mixed
                );
                return textInput;
            case EditorActionValueKind.Integer:
            case EditorActionValueKind.Number:
                var numberInput = new ScrubbableNumberInput(
                    contract.kind,
                    property.inspection.minimum,
                    property.inspection.maximum
                );
                CreateInspectorInput(target, name, string.Empty, label, value.GetRawText(), numberInput);
                ShowMixedValue(numberInput, mixed);
                if (!canEdit)
                {
                    BindReadOnlyInput(numberInput, binding);
                    return numberInput;
                }
                if (binding is not null)
                {
                    binding.update = (
                        next,
                        different,
                        _
                    ) => SetProjectedText(numberInput, next.GetRawText(), different);
                }
                numberInput.finishScrub = ConnectInspectorInput(
                    numberInput,
                    $"Change {label}",
                    text =>
                    {
                        if (TryInspectorNumber(numberInput, property.inspection, contract.kind, text, out string number))
                        {
                            Submit(numberInput, number);
                        }
                    },
                    submitOnCommit: property.requiresPausedPlay,
                    mixed: mixed
                );
                return numberInput;
            case EditorActionValueKind.Object:
                Control? members = CreateNumericMembers(
                    targets,
                    property,
                    label,
                    value,
                    rotation,
                    binding,
                    canEdit,
                    isDraftCurrent
                );
                if (members is not null)
                {
                    return members;
                }
                break;
            case EditorActionValueKind.Reference when targets.Length == 1:
                if (CreateSceneAssetField(target, property, label, value, canEdit) is { } assetField)
                {
                    return assetField;
                }
                break;
        }

        var display = new TextBlock
        {
            Text = mixed ? MIXED_VALUE : InspectorValueText(value),
            TextWrapping = TextWrapping.Wrap
        };
        if (binding is not null)
        {
            binding.update = (
                next,
                different,
                _
            ) => display.Text = different ? MIXED_VALUE : InspectorValueText(next);
        }
        return display;
    }

    private IReadOnlyList<AssetReferenceChoice> GetCollectionReferenceChoices(string contract)
        => m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
           ? assets.GetReferenceChoices(contract, AssetDeploymentScope.Runtime)
           : [];

    private ComboBox? CreateSceneAssetField(
        EditorObjectReference target,
        ScenePropertySnapshot property,
        string label,
        JsonElement value,
        bool canEdit
    ) {
        string name = property.inspection.name;
        if (ResolveSceneInspectorType(target) is not { } ownerType)
        {
            return null;
        }
        Type? type = m_inspectionMetadata.Resolve(ownerType, name) switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo member => member.PropertyType,
            _ => null
        };
        if (type is null || !typeof(AssetObject).IsAssignableFrom(type))
        {
            return null;
        }

        var assetType = new WeakReference<Type>(type);
        ComboBox picker = new AvaloniaFormFields(m_resolveAssetDrag).SelectAssetReference(
            label,
            value.GetString(),
            () => (
                assetType.TryGetTarget(out Type? declared)
                && m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
                ? assets.GetReferenceChoices(declared, AssetDeploymentScope.Runtime)
                : []
            ),
            token =>
            {
                if (canEdit)
                {
                    ApplyPropertyEdit(null, [target], property, JsonSerializer.Serialize(token));
                }
            }
        );
        picker.IsEnabled = canEdit;
        picker.Classes.Add("inspector-input");
        return picker;
    }

    private Grid? CreateNumericMembers(
        EditorObjectReference[] targets,
        ScenePropertySnapshot property,
        string label,
        JsonElement value,
        bool rotation,
        PropertyField? binding,
        bool canEdit,
        Func<bool>? isDraftCurrent
    ) {
        ScenePropertySnapshot[]? peers = binding?.peers;
        IReadOnlyList<EditorActionValueMember> members = property.contracts[0].members;
        if (value.ValueKind != JsonValueKind.Object || members.Count == 0)
        {
            return null;
        }
        var editable = new List<(string name, EditorActionValueKind kind)>(members.Count);
        foreach (EditorActionValueMember member in members)
        {
            EditorActionValueContract? declaration = property.contracts.FirstOrDefault(item => item.contract == member.contract);
            if ((canEdit && !member.canDecode) || !member.canEncode
                || declaration?.kind is not (EditorActionValueKind.Number or EditorActionValueKind.Integer)
            ) {
                return null;
            }
            editable.Add((member.name, declaration.kind));
        }

        bool batch = targets.Length > 1;
        bool showEuler = rotation && new[] { "x", "y", "z", "w" }.All(axis => editable.Any(member => member.name == axis));
        if (showEuler)
        {
            editable =
            [
                ("x", EditorActionValueKind.Number),
                ("y", EditorActionValueKind.Number),
                ("z", EditorActionValueKind.Number)
            ];
        }

        string[] axes = ["x", "y", "z", "w"];
        bool inline = editable.All(member => axes.Contains(member.name));
        if (inline)
        {
            editable.Sort((
                left,
                right
            ) => Array.IndexOf(axes, left.name).CompareTo(Array.IndexOf(axes, right.name)));
        }
        Grid fields = inline
                      ? new AvaloniaInspectorControls.MultiField { ColumnSpacing = 3 }
                      : new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 5, RowSpacing = 2 };
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var mixedAxes = new HashSet<string>(StringComparer.Ordinal);
        var inputs = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        if (!ReadAxes(value, peers))
        {
            return null;
        }
        string originalJson = value.GetRawText();
        if (binding is not null)
        {
            binding.update = (
                next,
                _,
                others
            ) =>
            {
                if (ReadAxes(next, others))
                {
                    originalJson = next.GetRawText();
                    foreach ((string axis, TextBox input) in inputs)
                    {
                        SetProjectedText(input, current[axis], mixedAxes.Contains(axis));
                    }
                }
            };
        }
        for (int i = 0; i < editable.Count; i++)
        {
            (string name, EditorActionValueKind kind) = editable[i];
            string memberLabel = inline ? name.ToUpperInvariant() : name;
            TextBlock axis = InspectorLabel(memberLabel);
            axis.Classes.Add("inspector-axis");
            var input = new ScrubbableNumberInput(kind, property.inspection.minimum, property.inspection.maximum);
            CreateInspectorInput(targets[0], property.inspection.name, name, $"{label} {memberLabel}", current[name], input);
            ShowMixedValue(input, mixedAxes.Contains(name));
            if (inline)
            {
                var member = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 3 };
                AddInspectorCell(member, axis, 0);
                AddInspectorCell(member, input, 1);
                fields.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                AddInspectorCell(fields, member, i);
            }
            else
            {
                fields.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(axis, i);
                Grid.SetRow(input, i);
                AddInspectorCell(fields, axis, 0);
                AddInspectorCell(fields, input, 1);
            }
            inputs.Add(name, input);
            if (!canEdit)
            {
                input.IsReadOnly = true;
                continue;
            }
            input.finishScrub = ConnectInspectorInput(input, $"Change {label}", text =>
            {
                if (!TryInspectorNumber(input, property.inspection, kind, text, out string number)
                    || (number == current[name] && !mixedAxes.Contains(name))
                ) {
                    return;
                }
                JsonObject replacement = JsonNode.Parse(originalJson)!.AsObject();
                if (showEuler)
                {
                    float Angle(string member) => float.Parse(member == name ? number : current[member], CultureInfo.InvariantCulture);
                    var euler = new Vector3(Angle("x"), Angle("y"), Angle("z"));
                    if (!float.IsFinite(euler.x) || !float.IsFinite(euler.y) || !float.IsFinite(euler.z))
                    {
                        SetInspectorError(input, "Enter a rotation within the supported range.");
                        return;
                    }
                    Quaternion quaternion = batch
                                            ? Quaternion.FromEulerAnglesXYZDegrees(euler).normalized
                                            : Quaternion.FromEulerAnglesZYXDegrees(euler).normalized;
                    replacement["x"] = quaternion.x;
                    replacement["y"] = quaternion.y;
                    replacement["z"] = quaternion.z;
                    replacement["w"] = quaternion.w;
                }
                else
                {
                    foreach ((string key, string prior) in current)
                    {
                        replacement[key] = JsonNode.Parse(name == key ? number : prior);
                    }
                }
                string memberName = showEuler ? $"euler.{name}" : name;
                string ReplacePeer(ScenePropertySnapshot peer)
                {
                    JsonObject result = JsonNode.Parse(peer.json!)!.AsObject();
                    if (!showEuler)
                    {
                        result[name] = JsonNode.Parse(number);
                        return result.ToJsonString();
                    }
                    using JsonDocument document = JsonDocument.Parse(peer.json!);
                    Vector3 prior = ReadInspectorEuler(document.RootElement, batch: true);
                    float angle = float.Parse(number, CultureInfo.InvariantCulture);
                    var angles = new Vector3(name == "x" ? angle : prior.x, name == "y" ? angle : prior.y, name == "z" ? angle : prior.z);
                    Quaternion rotationValue = Quaternion.FromEulerAnglesXYZDegrees(angles).normalized;
                    result["x"] = rotationValue.x;
                    result["y"] = rotationValue.y;
                    result["z"] = rotationValue.z;
                    result["w"] = rotationValue.w;
                    return result.ToJsonString();
                }
                bool applied = ApplyPropertyEdit(
                    input,
                    targets,
                    binding?.property ?? property,
                    replacement.ToJsonString(),
                    memberName,
                    isDraftCurrent,
                    binding?.peers,
                    ReplacePeer
                );
                if (applied)
                {
                    current[name] = number;
                    mixedAxes.Remove(name);
                }
            }, submitOnCommit: property.requiresPausedPlay, mixed: mixedAxes.Contains(name));
            input.ConfigureLabel(axis);
        }
        return fields;

        bool ReadAxes(
            JsonElement primary,
            ScenePropertySnapshot[]? others
        ) {
            mixedAxes.Clear();
            if (!Read(primary, compare: false))
            {
                return false;
            }
            foreach (ScenePropertySnapshot peer in others ?? [])
            {
                using JsonDocument peerDocument = JsonDocument.Parse(peer.json!);
                if (!Read(peerDocument.RootElement, compare: true))
                {
                    return false;
                }
            }
            return true;
        }

        bool Read(
            JsonElement source,
            bool compare
        ) {
            if (source.ValueKind != JsonValueKind.Object || members.Any(member => (
                !source.TryGetProperty(member.name, out JsonElement component) || component.ValueKind != JsonValueKind.Number
            ))) {
                return false;
            }
            Vector3 euler = showEuler ? ReadInspectorEuler(source, batch) : default;
            foreach ((string axis, _) in editable)
            {
                string text = showEuler
                              ? FormatAngle(axis switch { "x" => euler.x, "y" => euler.y, _ => euler.z })
                              : source.GetProperty(axis).GetRawText();
                if (!compare)
                {
                    current[axis] = text;
                }
                else if (current[axis] != text)
                {
                    mixedAxes.Add(axis);
                }
            }
            return true;
        }
    }

    private TextBox CreateInspectorInput(
        EditorObjectReference target,
        string property,
        string axis,
        string label,
        string original,
        TextBox? input = null
    ) {
        input ??= new TextBox();
        input.Classes.Add("inspector-input");
        input.Text = original;
        input.IsUndoEnabled = false;
        AutomationProperties.SetName(input, label);
        m_inspectorInputs.Add((target, property, axis), input);
        return input;
    }

    private Action<bool> ConnectInspectorInput(
        TextBox input,
        string editName,
        Action<string> change,
        bool submitOnCommit = false,
        bool mixed = false
    ) {
        string original = input.Text ?? string.Empty;
        string? pendingScrub = null;
        input.Tag = editName;
        input.TextChanging += (
            _,
            _
        ) =>
        {
            if (m_syncingInput)
            {
                original = input.Text ?? string.Empty;
                mixed = input.PlaceholderText == MIXED_VALUE;
                return;
            }
            if (!input.IsReadOnly)
            {
                string value = input.Text ?? string.Empty;
                bool scrub = input is ScrubbableNumberInput { isScrubbing: true };
                if (scrub)
                {
                    bool queued = pendingScrub is not null;
                    pendingScrub = value;
                    if (queued)
                    {
                        return;
                    }
                }
                m_enqueue(() =>
                {
                    if (scrub)
                    {
                        value = pendingScrub!;
                        pendingScrub = null;
                    }
                    if (m_inspectorInputs.ContainsValue(input))
                    {
                        if (m_inspectorEditInput != input)
                        {
                            FinishInspectorEdit();
                            m_inspectorEditInput = input;
                        }
                        SetInspectorError(input, null);
                        if (!submitOnCommit || scrub)
                        {
                            m_previewingProperty = submitOnCommit;
                            try
                            {
                                change(value);
                            }
                            finally
                            {
                                m_previewingProperty = false;
                            }
                        }
                    }
                });
            }
        };
        input.LostFocus += (
            _,
            _
        ) => QueueCompletion(cancel: submitOnCommit);
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key is Key.Enter or Key.Escape)
            {
                QueueCompletion(cancel: args.Key == Key.Escape);
                args.Handled = true;
            }
            else if (args.Key == Key.S && (args.KeyModifiers.HasFlag(KeyModifiers.Meta) || args.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                m_enqueue(() => m_execute(new EditorActionRequest(SceneActionIDs.SAVE), "Saved"));
                args.Handled = true;
            }
            else if (args.Key == Key.Z && (args.KeyModifiers.HasFlag(KeyModifiers.Meta) || args.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                string action = args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? REDO : UNDO;
                m_enqueue(() => m_execute(new EditorActionRequest(action), null));
                args.Handled = true;
            }
        };

        return QueueCompletion;

        void QueueCompletion(bool cancel)
        {
            string value = input.Text ?? string.Empty;
            bool scrub = input is ScrubbableNumberInput { isScrubbing: true };
            m_enqueue(() =>
            {
                bool submit = submitOnCommit && !scrub && !cancel && (mixed || value != original)
                              && m_inspectorEditInput == input && m_inspectorInputs.ContainsValue(input);
                CompleteInspectorInput(input, cancel);
                if (submit)
                {
                    change(value);
                }
            });
        }
    }

    private Func<bool> TrackPausedPropertyDraft()
    {
        Guid generation = m_inspectorGeneration;
        Func<bool> selectionIsCurrent = TrackInspectorSelection();
        return () => (
            generation == m_inspectorGeneration && selectionIsCurrent() && IsInspectorVisible()
            && m_context.modules.Get<IEditorPlayMode>().isPaused
        );
    }

    private void CompleteInspectorInput(
        TextBox input,
        bool cancel = false
    ) {
        if (m_inspectorEditInput == input)
        {
            FinishInspectorEdit(cancel);
        }
    }

    private (string action, object value) PropertyChange(
        EditorObjectReference[] targets,
        ScenePropertySnapshot property,
        string json,
        string? componentName,
        ScenePropertySnapshot[]? peers,
        Func<ScenePropertySnapshot, string>? replacePeer
    ) {
        ScenePropertyAssignment assignment = PropertyAssignment(property, json);
        string action = SceneActionIDs.SET_PROPERTY;
        object value = assignment;
        if (targets.Length > 1)
        {
            action = SceneActionIDs.SET_PROPERTIES;
            if (property.requiresPausedPlay)
            {
                if (peers is null || peers.Length != targets.Length - 1)
                {
                    throw new InvalidOperationException("The projected property selection changed.");
                }
                var replacements = new ScenePropertyAssignment[targets.Length];
                assignment.targetID = property.target.persistentID;
                replacements[0] = assignment;
                for (int i = 0; i < peers.Length; i++)
                {
                    ScenePropertySnapshot peer = peers[i];
                    replacements[i + 1] = PropertyAssignment(peer, replacePeer?.Invoke(peer) ?? json);
                    replacements[i + 1].targetID = peer.target.persistentID;
                }
                value = new ScenePropertyAssignments { assignments = replacements };
            }
            else
            {
                assignment.componentName = componentName;
                value = new ScenePropertyAssignments { assignments = [assignment] };
            }
        }
        return (action, value);
    }

    private bool ApplyPropertyEdit(
        TextBox? input,
        EditorObjectReference[] targets,
        ScenePropertySnapshot property,
        string json,
        string? componentName = null,
        Func<bool>? isCurrent = null,
        ScenePropertySnapshot[]? peers = null,
        Func<ScenePropertySnapshot, string>? replacePeer = null
    ) {
        (string action, object value) = PropertyChange(targets, property, json, componentName, peers, replacePeer);
        if (input is null || property.requiresPausedPlay && !m_previewingProperty)
        {
            QueueInspectorAction(action, value, targets, isCurrent, property);
            return true;
        }
        if (isCurrent is not null && !isCurrent())
        {
            FinishInspectorEdit(cancel: true);
            return false;
        }
        return UpdateInspectorEdit(input, action, value, targets);
    }

    private bool UpdateInspectorEdit(
        TextBox input,
        string action,
        object value,
        EditorObjectReference target
    ) => UpdateInspectorEdit(input, action, value, [target]);

    private bool UpdateInspectorEdit(
        TextBox input,
        string action,
        object value,
        EditorObjectReference[] targets
    ) {
        try
        {
            if (m_interactions.Describe(action).FirstOrDefault()?.generation != m_inspectorGeneration)
            {
                FinishInspectorEdit(cancel: true);
                m_reportStatus("The Editor extensions changed. Review the refreshed property value.");
                return false;
            }
            EditorActionRequest request = m_interactions.CreateRequest(action, value, targets);
            if (m_inspectorGesture is null)
            {
                EditorActionAvailability availability = m_interactions.Query(request);
                if (!availability.canExecute)
                {
                    SetInspectorError(input, availability.reason);
                    return false;
                }
                m_inspectorGesture = new EditorEditGesture(m_interactions, (string)input.Tag!);
            }
            EditorActionResult result = m_inspectorGesture.Execute(request);
            if (!result.succeeded)
            {
                FinishInspectorEdit(cancel: true);
                m_reportStatus(result.message);
            }
            return result.succeeded;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            SetInspectorError(input, exception.Message);
            return false;
        }
    }

    private void QueueInspectorAction(
        string action,
        object value,
        EditorObjectReference target
    ) => QueueInspectorAction(action, value, [target]);

    private void QueueInspectorAction(
        string action,
        object value,
        EditorObjectReference[] targets,
        Func<bool>? isCurrent = null,
        ScenePropertySnapshot? property = null
    ) {
        Guid generation = m_inspectorGeneration;
        m_enqueue(() =>
        {
            if (isCurrent is not null && !isCurrent())
            {
                m_requestRefresh();
                return;
            }
            if (!m_interactions.Describe(action).Any(descriptor => descriptor.generation == generation))
            {
                m_reportStatus("The Editor extensions changed. Review the refreshed property value.");
                m_requestRefresh();
                return;
            }
            try
            {
                EditorActionResult result = m_execute(m_interactions.CreateRequest(action, value, targets), null);
                if (property is not { requiresPausedPlay: true } || !InvalidatePlayProperty(property))
                {
                    m_requestRefresh();
                }
                else if (result.completion is not null)
                {
                    m_propertyCommit = result;
                }
            }
            catch (ArgumentException exception)
            {
                m_reportStatus(exception.Message);
                m_requestRefresh();
            }
        });
    }

    private void SetInspectorError(
        TextBox input,
        string? message
    ) {
        object? previous = ToolTip.GetTip(input);
        input.Classes.Set("invalid", message is not null);
        ToolTip.SetTip(input, message);
        if (message is not null || (previous is string error && m_readStatus() == error))
        {
            m_reportStatus(message);
        }
    }

    private bool TryInspectorNumber(
        TextBox input,
        InspectionPropertyState property,
        EditorActionValueKind kind,
        string text,
        out string number
    ) {
        number = text.Trim();
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
        {
            SetInspectorError(input, "Enter a finite number.");
            return false;
        }
        if (value < property.minimum || value > property.maximum)
        {
            SetInspectorError(input, FormattableString.Invariant($"Enter a value between {property.minimum} and {property.maximum}."));
            return false;
        }
        if (kind == EditorActionValueKind.Integer)
        {
            if (!System.Numerics.BigInteger.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            {
                SetInspectorError(input, "Enter a whole number.");
                return false;
            }
            number = integer.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // Preserve valid decimal and floating-point JSON without narrowing precision.
            try
            {
                using JsonDocument syntax = JsonDocument.Parse(number);
                return syntax.RootElement.ValueKind == JsonValueKind.Number;
            }
            catch (JsonException)
            {
                if (number.EndsWith('.') || number.EndsWith('e') || number.EndsWith('E') || number.EndsWith('+') || number.EndsWith('-'))
                {
                    return false;
                }
                number = value.ToString("R", CultureInfo.InvariantCulture);
            }
        }
        return true;
    }

    private void BindReadOnlyInput(
        TextBox input,
        PropertyField? binding
    ) {
        input.IsReadOnly = true;
        if (binding is not null)
        {
            binding.update = (
                next,
                mixed,
                _
            ) => SetProjectedText(input, InspectorValueText(next) ?? string.Empty, mixed);
        }
    }

    private void SetProjectedText(
        TextBox input,
        string text,
        bool mixed
    ) {
        string display = mixed ? string.Empty : text;
        input.PlaceholderText = mixed ? MIXED_VALUE : null;
        if (input.Text == display)
        {
            return;
        }
        m_syncingInput = true;
        try
        {
            input.Text = display;
        }
        finally
        {
            m_syncingInput = false;
        }
    }

    private static string FormatAngle(float degrees) => degrees.ToString("0.#####", CultureInfo.InvariantCulture);

    private static bool MatchesJson(
        JsonElement value,
        string json
    ) {
        using JsonDocument document = JsonDocument.Parse(json);
        return JsonElement.DeepEquals(value, document.RootElement);
    }

    private static string? InspectorValueText(JsonElement value)
        => value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();

    private static void ShowMixedValue(
        TextBox input,
        bool mixed
    ) {
        if (mixed)
        {
            input.Text = string.Empty;
            input.PlaceholderText = MIXED_VALUE;
        }
    }

    private static Vector3 ReadInspectorEuler(
        JsonElement value,
        bool batch
    ) {
        var quaternion = new Quaternion(
            value.GetProperty("x").GetSingle(),
            value.GetProperty("y").GetSingle(),
            value.GetProperty("z").GetSingle(),
            value.GetProperty("w").GetSingle()
        );
        return batch ? quaternion.ToEulerAnglesXYZDegrees() : quaternion.ToEulerAnglesZYXDegrees();
    }

    private static ScenePropertyAssignment PropertyAssignment(
        ScenePropertySnapshot property,
        string json
    ) => new()
    {
        property = property.inspection.name,
        valueContract = property.contracts[0].contract,
        expectedJson = property.requiresPausedPlay ? property.json : null,
        json = json
    };
}
