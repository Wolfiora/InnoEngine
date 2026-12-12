using System;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

using EngineColor = Inno.Core.Mathematics.Color;
using EngineVector4 = Inno.Core.Mathematics.Vector4;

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
        GraphDocument graph,
        GraphNodeRecord node
    ) {
        try
        {
            switch (node.definitionID)
            {
                case "inno.shader.constant":
                    AddConstantProperties(content, documents, node);
                    break;
                case "inno.shader.stage-input":
                    if (documents.ReadColorDefault(graph, node.id) is { } color)
                    {
                        AddColor(content, node.id, color);
                    }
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

    private void AddColor(
        StackPanel content,
        GraphNodeID nodeID,
        EngineVector4 current
    ) {
        Color color = Color.FromArgb(ToByte(current.w), ToByte(current.x), ToByte(current.y), ToByte(current.z));
        var swatch = new Border { Width = 12, Height = 12, Background = new SolidColorBrush(color) };
        AddTextValue<EngineColor>(
            content,
            "Default",
            $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}",
            ParseColor,
            value => queueEdit(
                "Edit Shader Color Default",
                (
                    documents,
                    graph
                ) => documents.WriteColorDefault(graph, nodeID, value)
            ),
            swatch
        );

        static byte ToByte(float component) => (byte)MathF.Round(Math.Clamp(component, 0f, 1f) * 255f);

        static (EngineColor value, string? error) ParseColor(string? text)
        {
            if (
                text is not { Length: 9 } || text[0] != '#'
                || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgba)
            ) {
                return (default, "Enter a color as #RRGGBBAA.");
            }
            var value = new EngineColor(
                (rgba >> 24) / 255f,
                ((rgba >> 16) & 255) / 255f,
                ((rgba >> 8) & 255) / 255f,
                (rgba & 255) / 255f
            );
            return (value, null);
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
        string rangeMessage = FormattableString.Invariant($"Enter a value between {minimum} and {maximum}.");
        AddTextValue<double>(content, label, formatted, ParseNumber, value =>
        {
            if ((integral ? value : (float)value) != current)
            {
                change(value);
            }
        });

        (double value, string? error) ParseNumber(string? text)
        {
            if (!double.TryParse(
                text,
                integral ? NumberStyles.Integer : NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double value
            ) || !double.IsFinite(value)
            ) {
                return (default, integral ? "Enter a whole number." : "Enter a finite number.");
            }
            return (value, value < minimum || value > maximum ? rangeMessage : null);
        }
    }

    private void AddTextValue<T>(
        StackPanel content,
        string label,
        string formatted,
        Func<string?, (T value, string? error)> parse,
        Action<T> change,
        Control? swatch = null
    ) {
        var input = new TextBox
        {
            Classes = { "inspector-input" },
            Text = formatted,
            InnerLeftContent = swatch,
            IsReadOnly = !canEdit
        };
        AutomationProperties.SetName(input, label);
        var error = new TextBlock
        {
            Classes = { "inspector-validation" },
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        };
        input.TextChanged += (
            _,
            _
        ) => Validate(out _);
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
            if (input.IsReadOnly || !isCurrent() || !Validate(out T value))
            {
                return;
            }
            ResetTextHistory();
            if (input.Text == formatted)
            {
                return;
            }
            formatted = input.Text!;
            change(value);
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

        bool Validate(out T value)
        {
            (value, string? message) = parse(input.Text);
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
        var caption = new TextBlock
        {
            Classes = { "secondary" },
            Text = label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new AvaloniaInspectorControls.FieldRow(caption, field)
        {
            ColumnDefinitions = new ColumnDefinitions("2*,3*"),
            ColumnSpacing = 6
        };
        Grid.SetColumn(field, 1);
        content.Children.Add(row);
    }
}
