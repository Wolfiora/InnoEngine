using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Inno.Core.Mathematics;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private readonly Dictionary<(EditorObjectReference target, string property, string axis), TextBox> m_inspectorInputs = [];
    private EditorEditGesture? m_inspectorGesture;
    private TextBox? m_inspectorEditInput;

    private Control CreatePropertyField(
        EditorObjectReference target,
        ScenePropertySnapshot property,
        string label,
        bool rotation
    ) {
        if (property.json is not { } json || property.contracts.Count == 0)
        {
            var unavailable = new TextBlock { Text = "Unavailable", TextWrapping = TextWrapping.Wrap };
            ToolTip.SetTip(unavailable, property.unavailableReason);
            return unavailable;
        }

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement value = document.RootElement;
        EditorActionValueContract contract = property.contracts[0];
        if (!property.inspection.isReadOnly && m_inspectorGeneration != Guid.Empty)
        {
            string name = property.inspection.name;
            switch (contract.kind)
            {
                case EditorActionValueKind.Boolean:
                    var checkBox = new CheckBox { Classes = { "inspector-toggle" }, IsChecked = value.GetBoolean() };
                    AutomationProperties.SetName(checkBox, label);
                    checkBox.IsCheckedChanged += (
                        _,
                        _
                    ) =>
                        QueueInspectorAction(
                            SceneActionIDs.C_SET_PROPERTY,
                            PropertyAssignment(property, checkBox.IsChecked == true ? "true" : "false"),
                            target
                        );
                    return checkBox;
                case EditorActionValueKind.Enum:
                    List<string> options = contract.names.ToList();
                    string current = value.GetString()!;
                    if (!options.Contains(current))
                    {
                        options.Insert(0, current);
                    }
                    ComboBox choice = CreateInspectorChoice(options, options.IndexOf(current), label);
                    choice.SelectionChanged += (
                        _,
                        _
                    ) =>
                    {
                        if (choice.SelectedItem is string selected)
                        {
                            QueueInspectorAction(
                                SceneActionIDs.C_SET_PROPERTY,
                                PropertyAssignment(property, JsonSerializer.Serialize(selected)),
                                target
                            );
                        }
                    };
                    return choice;
                case EditorActionValueKind.Text:
                    TextBox textInput = CreateInspectorInput(target, name, string.Empty, label, value.GetString() ?? string.Empty);
                    ConnectInspectorInput(textInput, $"Change {label}", text =>
                        UpdateInspectorEdit(
                            textInput,
                            SceneActionIDs.C_SET_PROPERTY,
                            PropertyAssignment(property, JsonSerializer.Serialize(text)),
                            target
                        ));
                    return textInput;
                case EditorActionValueKind.Integer:
                case EditorActionValueKind.Number:
                    TextBox numberInput = CreateInspectorInput(target, name, string.Empty, label, value.GetRawText());
                    ConnectInspectorInput(numberInput, $"Change {label}", text =>
                    {
                        if (TryInspectorNumber(numberInput, property.inspection, contract.kind, text, out string number))
                        {
                            UpdateInspectorEdit(numberInput, SceneActionIDs.C_SET_PROPERTY, PropertyAssignment(property, number), target);
                        }
                    });
                    return numberInput;
                case EditorActionValueKind.Object:
                    Control? members = CreateNumericMembers(target, property, label, value, rotation);
                    if (members is not null)
                    {
                        return members;
                    }
                    break;
            }
        }

        return new TextBlock
        {
            Text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(),
            TextWrapping = TextWrapping.Wrap
        };
    }

    private Grid? CreateNumericMembers(
        EditorObjectReference target,
        ScenePropertySnapshot property,
        string label,
        JsonElement value,
        bool rotation
    ) {
        IReadOnlyList<EditorActionValueMember> members = property.contracts[0].members;
        if (value.ValueKind != JsonValueKind.Object || members.Count == 0)
        {
            return null;
        }
        var editable = new List<(string name, EditorActionValueKind kind, string value)>(members.Count);
        foreach (EditorActionValueMember member in members)
        {
            EditorActionValueContract? declaration = property.contracts.FirstOrDefault(item => item.contract == member.contract);
            if (!member.canDecode || !member.canEncode
                || declaration?.kind is not (EditorActionValueKind.Number or EditorActionValueKind.Integer)
                || !value.TryGetProperty(member.name, out JsonElement component)
                || component.ValueKind != JsonValueKind.Number
            ) {
                return null;
            }
            editable.Add((member.name, declaration.kind, component.GetRawText()));
        }

        bool showEuler = rotation && new[] { "x", "y", "z", "w" }.All(axis => editable.Any(member => member.name == axis));
        if (showEuler)
        {
            var quaternion = new Quaternion(
                value.GetProperty("x").GetSingle(),
                value.GetProperty("y").GetSingle(),
                value.GetProperty("z").GetSingle(),
                value.GetProperty("w").GetSingle()
            );
            Vector3 euler = quaternion.ToEulerAnglesZYXDegrees();
            editable =
            [
                ("x", EditorActionValueKind.Number, FormatAngle(euler.x)),
                ("y", EditorActionValueKind.Number, FormatAngle(euler.y)),
                ("z", EditorActionValueKind.Number, FormatAngle(euler.z))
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
        var fields = new Grid { ColumnSpacing = inline ? 3 : 5 };
        if (inline)
        {
            fields.SizeChanged += (
                _,
                args
            ) => LayoutInspectorAxes(fields, args.NewSize.Width >= 61 * editable.Count);
        }
        else
        {
            fields.ColumnDefinitions = new ColumnDefinitions("2*,3*");
            fields.RowSpacing = 2;
        }
        Dictionary<string, string> current = editable.ToDictionary(member => member.name, member => member.value, StringComparer.Ordinal);
        string originalJson = value.GetRawText();
        for (int i = 0; i < editable.Count; i++)
        {
            (string name, EditorActionValueKind kind, string original) = editable[i];
            string memberLabel = inline ? name.ToUpperInvariant() : name;
            TextBlock axis = InspectorLabel(memberLabel);
            axis.Classes.Add("inspector-axis");
            TextBox input = CreateInspectorInput(target, property.inspection.name, name, $"{label} {memberLabel}", original);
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
            ConnectInspectorInput(input, $"Change {label}", text =>
            {
                if (!TryInspectorNumber(input, property.inspection, kind, text, out string number) || number == current[name])
                {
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
                    Quaternion quaternion = Quaternion.FromEulerAnglesZYXDegrees(euler).normalized;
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
                if (UpdateInspectorEdit(
                    input,
                    SceneActionIDs.C_SET_PROPERTY,
                    PropertyAssignment(property, replacement.ToJsonString()),
                    target
                )) {
                    current[name] = number;
                }
            });
        }
        return fields;
    }

    private TextBox CreateInspectorInput(
        EditorObjectReference target,
        string property,
        string axis,
        string label,
        string original
    ) {
        var input = new TextBox { Classes = { "inspector-input" }, Text = original, IsUndoEnabled = false };
        AutomationProperties.SetName(input, label);
        m_inspectorInputs.Add((target, property, axis), input);
        return input;
    }

    private void ConnectInspectorInput(
        TextBox input,
        string editName,
        Action<string> change
    ) {
        input.Tag = editName;
        input.TextChanging += (
            _,
            _
        ) =>
        {
            if (!input.IsReadOnly)
            {
                string value = input.Text ?? string.Empty;
                m_pending.Enqueue(() =>
                {
                    if (m_inspectorInputs.ContainsValue(input))
                    {
                        if (m_inspectorEditInput != input)
                        {
                            FinishInspectorEdit();
                            m_inspectorEditInput = input;
                        }
                        SetInspectorError(input, null);
                        change(value);
                    }
                });
            }
        };
        input.LostFocus += (
            _,
            _
        ) => m_pending.Enqueue(() => CompleteInspectorInput(input));
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key is Key.Enter or Key.Escape)
            {
                bool cancel = args.Key == Key.Escape;
                m_pending.Enqueue(() => CompleteInspectorInput(input, cancel));
                args.Handled = true;
            }
            else if (args.Key == Key.S && (args.KeyModifiers.HasFlag(KeyModifiers.Meta) || args.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                OnSave(input, args);
                args.Handled = true;
            }
            else if (args.Key == Key.Z && (args.KeyModifiers.HasFlag(KeyModifiers.Meta) || args.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                if (args.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    OnRedo(input, args);
                }
                else
                {
                    OnUndo(input, args);
                }
                args.Handled = true;
            }
        };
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

    private bool UpdateInspectorEdit(
        TextBox input,
        string action,
        object value,
        EditorObjectReference target
    ) {
        try
        {
            if (m_interactions.Describe(action).FirstOrDefault()?.generation != m_inspectorGeneration)
            {
                FinishInspectorEdit(cancel: true);
                Status.Text = "The Editor extensions changed. Review the refreshed property value.";
                return false;
            }
            EditorActionRequest request = m_interactions.CreateRequest(action, value, [target]);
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
                Status.Text = result.message;
            }
            else
            {
                m_refreshPending = true;
            }
            return result.succeeded;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            SetInspectorError(input, exception.Message);
            return false;
        }
    }

    private void FinishInspectorEdit(bool cancel = false)
    {
        if (m_inspectorEditInput is { } input)
        {
            SetInspectorError(input, null);
            m_inspectorEditInput = null;
            m_refreshPending = true;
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
                        Status.Text = result.message;
                    }
                }
                else
                {
                    gesture.Commit();
                }
            }
            catch (InvalidOperationException exception)
            {
                Status.Text = exception.Message;
            }
        }
    }

    private void QueueInspectorAction(
        string action,
        object value,
        EditorObjectReference target
    ) {
        Guid generation = m_inspectorGeneration;
        m_pending.Enqueue(() =>
        {
            if (!m_interactions.Describe(action).Any(descriptor => descriptor.generation == generation))
            {
                Status.Text = "The Editor extensions changed. Review the refreshed property value.";
                m_refreshPending = true;
                return;
            }
            try
            {
                Execute(m_interactions.CreateRequest(action, value, [target]));
                m_refreshPending = true;
            }
            catch (ArgumentException exception)
            {
                Status.Text = exception.Message;
                m_refreshPending = true;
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
        if (message is not null || (previous is string error && Status.Text == error))
        {
            Status.Text = message;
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

    private static void LayoutInspectorAxes(
        Grid fields,
        bool horizontal
    ) {
        if (horizontal == (fields.RowDefinitions.Count == 0))
        {
            return;
        }
        fields.RowDefinitions.Clear();
        fields.ColumnDefinitions.Clear();
        fields.RowSpacing = horizontal ? 0 : 2;
        for (int i = 0; i < fields.Children.Count; i++)
        {
            if (horizontal)
            {
                fields.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            }
            else
            {
                fields.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            }
            Grid.SetColumn(fields.Children[i], horizontal ? i : 0);
            Grid.SetRow(fields.Children[i], horizontal ? 0 : i);
        }
    }

    private static string FormatAngle(float degrees) => degrees.ToString("0.#####", CultureInfo.InvariantCulture);

    private static ScenePropertyAssignment PropertyAssignment(
        ScenePropertySnapshot property,
        string json
    ) => new()
    {
        property = property.inspection.name,
        valueContract = property.contracts[0].contract,
        json = json
    };
}
