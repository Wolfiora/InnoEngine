using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Inno.Editor.Avalonia;

internal sealed class InlineEditableCaption : Border
{
    private readonly TextBlock m_label;

    internal InlineEditableCaption(TextBlock label)
    {
        m_label = label;
        Child = label;
        Focusable = true;
    }

    internal string? text
    {
        get => m_label.Text;
        set => m_label.Text = value;
    }

    internal void BindRename(Action rename) => new AvaloniaRenameGesture(m_label).Bind(rename);

    internal bool BeginEdit(
        string initial,
        Func<string, string?> submit
    ) {
        if (!ReferenceEquals(Child, m_label) || !this.IsAttachedToVisualTree())
        {
            return false;
        }
        var input = new TextBox
        {
            Classes = { "inspector-input" },
            Text = initial,
            TextAlignment = m_label.TextAlignment,
            MinWidth = 0
        };
        AutomationProperties.SetName(input, "Name");
        bool editing = true;
        input.AddHandler(InputElement.KeyDownEvent, (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                _ = Submit();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                Finish();
                args.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        input.LostFocus += (
            _,
            _
        ) =>
        {
            if (editing && (!this.IsAttachedToVisualTree() || !Submit()))
            {
                Finish();
            }
        };
        Child = input;
        input.Focus();
        input.SelectAll();
        return true;

        bool Submit()
        {
            string value = input.Text?.Trim() ?? string.Empty;
            string? error = value == initial ? null : value.Length == 0 ? "Enter a name." : submit(value);
            if (error is not null)
            {
                ToolTip.SetTip(input, error);
                ToolTip.SetIsOpen(input, input.IsFocused);
                return false;
            }
            Finish();
            return true;
        }

        void Finish()
        {
            editing = false;
            bool restoreFocus = input.IsFocused;
            ToolTip.SetIsOpen(input, false);
            Child = m_label;
            if (restoreFocus)
            {
                Focus();
            }
        }
    }

    internal static InlineEditableCaption ReplaceLabel(
        Panel parent,
        TextBlock label
    ) {
        int index = parent.Children.IndexOf(label);
        int column = Grid.GetColumn(label);
        parent.Children.RemoveAt(index);
        var caption = new InlineEditableCaption(label);
        Grid.SetColumn(caption, column);
        parent.Children.Insert(index, caption);
        return caption;
    }

    internal static bool IsEditingSource(object? source)
        => (source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null;
}
