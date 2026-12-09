using System;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaShaderNodeFields(
    bool canEdit,
    bool inline,
    Func<bool> isCurrent,
    Action<string, Action<ShaderDocuments, GraphDocument>> queueEdit,
    Action<KeyEventArgs>? handleDocumentShortcut = null
) {
    internal void Add(
        StackPanel content,
        ShaderDocuments documents,
        GraphNodeRecord node
    ) {
        try
        {
            switch (node.definitionID)
            {
                case "inno.shader.constant":
                    AddConstantProperties(content, documents, node);
                    break;
                case "inno.shader.binary":
                    Choice(
                        "Operation",
                        "operation",
                        "add",
                        ["add", "subtract", "multiply", "divide", "minimum", "maximum", "equal", "less-than"]
                    );
                    Choice("Type", "type", "float", ["float", "float2", "float3", "float4", "int", "uint"]);
                    break;
                case "inno.shader.construct":
                    Choice(
                        "Type",
                        "type",
                        "float4",
                        ["float2", "float3", "float4", "int2", "int3", "int4", "uint2", "uint3", "uint4", "float3x3", "float4x4"]
                    );
                    break;
                case "inno.shader.select":
                    Choice("Type", "type", "float", ["float", "float2", "float3", "float4", "int", "uint", "bool"]);
                    break;
                case "inno.shader.extract":
                    Choice("Type", "type", "float4", ["float2", "float3", "float4", "float3x3", "float4x4"]);
                    AddNumber(
                        content,
                        "Component",
                        documents.ReadNodeValue(node, "index", 0),
                        0,
                        int.MaxValue,
                        value => Write("index", (int)value)
                    );
                    break;
                case "inno.shader.sample":
                    Choice(
                        "Type",
                        "type",
                        "sampled-texture2d",
                        ["sampled-texture2d", "sampled-texture2d-array", "sampled-texture3d", "sampled-texture-cube"]
                    );
                    AddToggle(
                        content,
                        "Explicit LOD",
                        documents.ReadNodeValue(node, "explicitLevel", false),
                        value => Write("explicitLevel", value)
                    );
                    break;
            }
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            content.Children.Add(new TextBlock { Classes = { "inspector-validation" }, Text = failure.Message });
        }

        void Choice(
            string label,
            string key,
            string defaultValue,
            string[] options
        ) => AddChoice(content, label, documents.ReadNodeValue(node, key, defaultValue), options, value => Write(key, value));

        void Write<T>(
            string key,
            T value
        ) => QueueNodeProperty(node.id, key, value);
    }

    private void AddConstantProperties(
        StackPanel content,
        ShaderDocuments documents,
        GraphNodeRecord node
    ) {
        string type = documents.ReadNodeValue(node, "type", "float");
        AddChoice(content, "Type", type, ["float", "int", "uint", "bool"], value => queueEdit("Change Constant Type", (
            owner,
            graph
        ) =>
        {
            if (graph.FindNode(node.id) is not { } candidate)
            {
                return;
            }
            owner.WriteNodeValue(candidate, "type", value);
            switch (value)
            {
                case "float":
                    owner.WriteNodeValue(candidate, "value", 0f);
                    break;
                case "int":
                    owner.WriteNodeValue(candidate, "value", 0);
                    break;
                case "uint":
                    owner.WriteNodeValue(candidate, "value", 0u);
                    break;
                case "bool":
                    owner.WriteNodeValue(candidate, "value", false);
                    break;
            }
        }));
        switch (type)
        {
            case "float":
                AddNumber(
                    content,
                    "Value",
                    documents.ReadNodeValue(node, "value", 0f),
                    -float.MaxValue,
                    float.MaxValue,
                    value => QueueNodeProperty(node.id, "value", (float)value),
                    integral: false
                );
                break;
            case "int":
                AddNumber(
                    content,
                    "Value",
                    documents.ReadNodeValue(node, "value", 0),
                    int.MinValue,
                    int.MaxValue,
                    value => QueueNodeProperty(node.id, "value", (int)value)
                );
                break;
            case "uint":
                AddNumber(
                    content,
                    "Value",
                    documents.ReadNodeValue(node, "value", 0u),
                    0,
                    uint.MaxValue,
                    value => QueueNodeProperty(node.id, "value", (uint)value)
                );
                break;
            case "bool":
                AddToggle(
                    content,
                    "Value",
                    documents.ReadNodeValue(node, "value", false),
                    value => QueueNodeProperty(node.id, "value", value)
                );
                break;
        }
    }

    private void QueueNodeProperty<T>(
        GraphNodeID id,
        string key,
        T value
    ) => queueEdit("Edit Shader Node", (
        documents,
        graph
    ) =>
    {
        if (graph.FindNode(id) is { } node)
        {
            documents.WriteNodeValue(node, key, value);
        }
    });

    private void AddChoice(
        StackPanel content,
        string label,
        string current,
        string[] options,
        Action<string> change
    ) {
        var choice = new ComboBox
        {
            Classes = { "inspector-input" },
            ItemsSource = options,
            SelectedItem = Array.IndexOf(options, current) >= 0 ? current : null,
            PlaceholderText = current,
            IsEnabled = canEdit
        };
        AutomationProperties.SetName(choice, label);
        choice.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (isCurrent() && choice.SelectedItem is string selected && selected != current)
            {
                change(selected);
            }
        };
        AddField(content, label, choice);
    }

    private void AddToggle(
        StackPanel content,
        string label,
        bool current,
        Action<bool> change
    ) {
        var toggle = new CheckBox
        {
            Classes = { "inspector-toggle" },
            Content = label,
            IsChecked = current,
            IsEnabled = canEdit
        };
        toggle.IsCheckedChanged += (
            _,
            _
        ) =>
        {
            if (isCurrent() && toggle.IsChecked is bool selected && selected != current)
            {
                change(selected);
            }
        };
        content.Children.Add(toggle);
    }

    private void AddNumber(
        StackPanel content,
        string label,
        double current,
        double minimum,
        double maximum,
        Action<double> change,
        bool integral = true
    ) {
        string formatted = integral
                           ? current.ToString(CultureInfo.InvariantCulture)
                           : ((float)current).ToString(CultureInfo.InvariantCulture);
        var input = new TextBox
        {
            Classes = { "inspector-input" },
            Text = formatted,
            IsReadOnly = !canEdit
        };
        AutomationProperties.SetName(input, label);
        var error = new TextBlock
        {
            Classes = { "inspector-validation" },
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        };
        string rangeMessage = FormattableString.Invariant($"Enter a value between {minimum} and {maximum}.");
        input.TextChanged += (
            _,
            _
        ) => ReadNumber(out _);
        input.LostFocus += (
            _,
            _
        ) =>
        {
            Commit();
            if (error.IsVisible)
            {
                input.Text = formatted;
            }
        };
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                Commit();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                input.Text = formatted;
                ResetTextHistory();
                args.Handled = true;
            }
        };
        if (handleDocumentShortcut is not null)
        {
            input.AddHandler(InputElement.KeyDownEvent, OnDocumentShortcut, RoutingStrategies.Tunnel);
        }
        AddField(content, label, input);
        if (!inline)
        {
            content.Children.Add(error);
        }

        void Commit()
        {
            if (input.IsReadOnly || !isCurrent() || !ReadNumber(out double value))
            {
                return;
            }
            ResetTextHistory();
            if (input.Text == formatted)
            {
                return;
            }
            formatted = input.Text!;
            if ((integral ? value : (float)value) != current)
            {
                change(value);
            }
        }

        void OnDocumentShortcut(
            object? sender,
            KeyEventArgs args
        ) {
            if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
            {
                return;
            }
            if (args.Key == Key.S)
            {
                Commit();
                if (error.IsVisible)
                {
                    args.Handled = true;
                    return;
                }
            }
            else if (args.Key is Key.Z or Key.Y)
            {
                bool redo = args.Key == Key.Y || (args.KeyModifiers & KeyModifiers.Shift) != 0;
                if (input.Text != formatted || (redo ? input.CanRedo : input.CanUndo))
                {
                    // Keep uncommitted edits in the text box's history.
                    if (redo)
                    {
                        input.Redo();
                    }
                    else
                    {
                        input.Undo();
                    }
                    args.Handled = true;
                    return;
                }
            }
            handleDocumentShortcut?.Invoke(args);
        }

        void ResetTextHistory()
        {
            if (handleDocumentShortcut is not null)
            {
                // The document owns history after an inline edit is committed or cancelled.
                input.IsUndoEnabled = false;
                input.IsUndoEnabled = true;
            }
        }

        bool ReadNumber(out double value)
        {
            string? message = null;
            if (!double.TryParse(
                input.Text,
                integral ? NumberStyles.Integer : NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value
            ) || !double.IsFinite(value)
            ) {
                message = integral ? "Enter a whole number." : "Enter a finite number.";
            }
            else if (value < minimum || value > maximum)
            {
                message = rangeMessage;
            }
            input.Classes.Set("invalid", message is not null);
            error.Text = message;
            error.IsVisible = message is not null;
            AutomationProperties.SetHelpText(input, message);
            ToolTip.SetTip(input, message);
            input.Classes.Set("invalid", message is not null);
            return message is null;
        }
    }

    private static void AddField(
        StackPanel content,
        string label,
        Control field
    ) {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 6 };
        var caption = new TextBlock
        {
            Classes = { "secondary" },
            Text = label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(field, 1);
        row.Children.Add(caption);
        row.Children.Add(field);
        content.Children.Add(row);
    }
}
