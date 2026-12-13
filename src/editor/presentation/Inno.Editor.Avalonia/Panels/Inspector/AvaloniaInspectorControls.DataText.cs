using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

public sealed partial class AvaloniaInspectorControls
{
    internal Control CreateDataText(
        string label,
        JsonNode? value,
        bool text,
        Action<JsonNode?> commit,
        EditorActionValueKind? numberKind = null,
        TextBlock? valueLabel = null
    ) {
        string original = text ? value?.GetValue<string>() ?? string.Empty : value?.ToJsonString() ?? "null";
        Action? finishScrub = null;
        AvaloniaInspector.ScrubbableNumberInput? numeric = null;
        if (numberKind is { } kind)
        {
            numeric = new AvaloniaInspector.ScrubbableNumberInput(
                this,
                kind,
                null,
                null,
                action => Dispatcher.UIThread.Post(action),
                (
                    _,
                    _
                ) => finishScrub?.Invoke()
            );
        }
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
        finishScrub = Submit;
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
        if (valueLabel is not null)
        {
            numeric.ConfigureLabel(valueLabel);
            return field;
        }
        return CreatePropertyRow(label, field, configureLabel: numeric.ConfigureLabel);
    }
}
