using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorListEditor<T> : ContentControl
{
    private readonly List<T> m_items;
    private readonly Func<string, T, Action<T>, Control> m_draw;
    private readonly Func<IReadOnlyList<T>, T> m_create;
    private readonly Action<IReadOnlyList<T>> m_change;
    private readonly Predicate<T>? m_canAdd;
    private readonly bool m_canEdit;
    private readonly bool m_canReorder;
    private readonly StackPanel m_rows = new() { Spacing = 1 };
    private readonly TextBlock m_size = new() { Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button m_add = new() { Content = "+", Classes = { "inspector-list-button" } };
    private readonly Button m_remove = new() { Content = "−", Classes = { "inspector-list-button" } };
    private int m_selected = -1;

    internal InspectorListEditor(
        string title,
        IEnumerable<T> items,
        Func<string, T, Action<T>, Control> draw,
        Func<IReadOnlyList<T>, T> create,
        Action<IReadOnlyList<T>> change,
        bool canEdit = true,
        bool canReorder = true,
        Predicate<T>? canAdd = null,
        bool propertyHeader = false
    ) {
        m_items = new List<T>(items);
        m_draw = draw;
        m_create = create;
        m_change = change;
        m_canAdd = canAdd;
        m_canEdit = canEdit;
        m_canReorder = canReorder && canEdit;

        AutomationProperties.SetName(m_size, $"{title} size");
        AutomationProperties.SetName(m_add, $"Add {title} item");
        AutomationProperties.SetName(m_remove, $"Remove selected {title} item");
        ToolTip.SetTip(m_add, "Add item");
        ToolTip.SetTip(m_remove, "Remove selected item");
        m_add.Click += (
            _,
            _
        ) => Add();
        m_remove.Click += (
            _,
            _
        ) => Remove();
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 1,
            IsVisible = canEdit,
            Children = { m_add, m_remove }
        };
        var body = new StackPanel { Classes = { "inspector-list" }, Spacing = 4, Children = { m_rows, tools } };
        Classes.Set("inspector-property-list", propertyHeader);
        Content = AvaloniaInspectorControls.CreateInspectorSection(
            title,
            body,
            fullWidth: false,
            headerAction: m_size,
            propertyHeader: propertyHeader
        );
        Rebuild();
    }

    private void Add()
    {
        T item = m_create(m_items);
        if (m_canAdd?.Invoke(item) == false)
        {
            return;
        }
        int index = m_items.Count;
        m_items.Add(item);
        m_rows.Children.Add(CreateRow(index));
        Select(index);
        Changed();
    }

    private void Remove()
    {
        if (m_selected < 0)
        {
            return;
        }
        m_items.RemoveAt(m_selected);
        m_selected = Math.Min(m_selected, m_items.Count - 1);
        Rebuild();
        Changed();
    }

    private void Move(
        int from,
        int to
    ) {
        if (to < 0 || to >= m_items.Count || from == to)
        {
            return;
        }
        T item = m_items[from];
        m_items.RemoveAt(from);
        m_items.Insert(to, item);
        m_selected = to;
        Rebuild();
        Changed();
    }

    private void Rebuild()
    {
        m_rows.Children.Clear();
        for (int index = 0; index < m_items.Count; index++)
        {
            m_rows.Children.Add(CreateRow(index));
        }
        Select(m_selected);
        UpdateTools();
    }

    private void Select(int index)
    {
        m_selected = index;
        for (int row = 0; row < m_rows.Children.Count; row++)
        {
            m_rows.Children[row].Classes.Set("selected", row == index);
        }
        m_remove.IsEnabled = index >= 0;
    }

    private void Changed()
    {
        UpdateTools();
        m_change(m_items);
    }

    private void UpdateTools()
    {
        m_size.Text = m_items.Count.ToString(CultureInfo.InvariantCulture);
        m_add.IsEnabled = m_canEdit && (m_canAdd is null || m_canAdd(m_create(m_items)));
    }

    private Control CreateRow(int index)
    {
        string label = $"Element {index}";
        Control field = m_draw(label, m_items[index], value =>
        {
            m_items[index] = value;
            Changed();
        });
        field.IsEnabled = m_canEdit;
        var caption = new TextBlock
        {
            Text = label,
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 4,
            RowSpacing = 3
        };
        if (m_canReorder)
        {
            content.Children.Add(CreateHandle(index, label));
        }
        Grid.SetColumn(caption, 1);
        Grid.SetColumn(field, 1);
        Grid.SetRow(field, 1);
        content.Children.Add(caption);
        content.Children.Add(field);
        var row = new Border { Classes = { "inspector-list-row" }, Child = content };
        row.AddHandler(InputElement.PointerPressedEvent, (
            _,
            _
        ) => Select(index), RoutingStrategies.Bubble, handledEventsToo: true);
        row.GotFocus += (
            _,
            _
        ) => Select(index);
        return row;
    }

    private Control CreateHandle(
        int index,
        string label
    ) {
        var grip = new UniformGrid
        {
            Columns = 2,
            Rows = 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (int dotIndex = 0; dotIndex < 6; dotIndex++)
        {
            var dot = new Ellipse { Width = 2, Height = 2, Margin = new Thickness(1) };
            dot.Bind(Shape.FillProperty, new DynamicResourceExtension("EditorSecondaryTextBrush"));
            grip.Children.Add(dot);
        }
        var handle = new Border
        {
            Child = grip,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Focusable = true,
            MinHeight = 16,
            Padding = new Thickness(3, 0)
        };
        AutomationProperties.SetName(handle, $"Reorder {label}");
        ToolTip.SetTip(handle, "Drag to reorder or use Alt + ↑ / ↓");
        handle.PointerPressed += (
            _,
            args
        ) =>
        {
            if (args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
            {
                Select(index);
                handle.Focus();
                args.Pointer.Capture(handle);
                args.Handled = true;
            }
        };
        handle.PointerReleased += (
            _,
            args
        ) =>
        {
            if (args.Pointer.Captured != handle)
            {
                return;
            }
            args.Pointer.Capture(null);
            double y = args.GetPosition(m_rows).Y;
            int target = 0;
            while (target < m_rows.Children.Count - 1 && y > m_rows.Children[target].Bounds.Bottom)
            {
                target++;
            }
            Move(index, target);
            args.Handled = true;
        };
        handle.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.KeyModifiers == KeyModifiers.Alt && args.Key is Key.Up or Key.Down)
            {
                int target = index + (args.Key == Key.Up ? -1 : 1);
                Move(index, target);
                if (target >= 0 && target < m_rows.Children.Count && m_selected == target
                    && m_rows.Children[target] is Border { Child: Grid row }
                ) {
                    row.Children[0].Focus();
                }
                args.Handled = true;
            }
        };
        return handle;
    }
}
