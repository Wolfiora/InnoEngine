using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
using Avalonia.Threading;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorListEditor<T> : ContentControl, AvaloniaInspectorControls.IInspectorPropertyHeader
{
    private readonly AvaloniaInspectorControls m_inspectorControls = new();
    private readonly AvaloniaRenameGesture m_renameGesture = new();
    private readonly List<T> m_items;
    private readonly List<int> m_valueOrder;
    private readonly InspectorCollectionOrder? m_displayOrder;
    private readonly Func<T, string>? m_identity;
    private readonly Func<int, TextBlock, T, Action<T>, Control> m_draw;
    private readonly Func<IReadOnlyList<T>, T> m_create;
    private readonly Action<IReadOnlyList<T>> m_change;
    private readonly Predicate<T>? m_canAdd;
    private readonly Func<IReadOnlyList<T>, int, T, string?>? m_validate;
    private readonly Func<T, string?>? m_getName;
    private readonly Func<T, string, T>? m_rename;
    private readonly bool m_canEdit;
    private readonly bool m_canReorder;
    private readonly bool m_canChangeCount;
    private readonly bool m_useEmptyName;
    private readonly AvaloniaInspectorControls.InspectorSection m_section;
    private readonly StackPanel m_rows = new() { Spacing = 1 };
    private readonly TextBlock m_size = new() { Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button m_add = new() { Content = "+", Classes = { "inspector-list-button" } };
    private readonly Button m_remove = new() { Content = "−", Classes = { "inspector-list-button" } };
    private int m_selected = -1;
    private int m_nextValueOrder;

    internal InspectorListEditor(
        string title,
        IEnumerable<T> items,
        Func<int, TextBlock, T, Action<T>, Control> draw,
        Func<IReadOnlyList<T>, T> create,
        Action<IReadOnlyList<T>> change,
        bool canEdit = true,
        bool canReorder = true,
        Predicate<T>? canAdd = null,
        Func<IReadOnlyList<T>, int, T, string?>? validate = null,
        Func<T, string?>? getName = null,
        Func<T, string, T>? rename = null,
        InspectorCollectionOrder? displayOrder = null,
        Func<T, string>? identity = null,
        bool useEmptyName = false,
        bool canChangeCount = true
    ) {
        T[] original = items.ToArray();
        m_displayOrder = displayOrder;
        m_identity = identity;
        IEnumerable<int> indices = displayOrder is not null && identity is not null
                                   ? displayOrder.Indices(original.Select(identity))
                                   : Enumerable.Range(0, original.Length);
        m_valueOrder = indices.ToList();
        m_items = m_valueOrder.Select(index => original[index]).ToList();
        m_nextValueOrder = original.Length;
        m_useEmptyName = useEmptyName;
        m_draw = draw;
        m_create = create;
        m_change = change;
        m_canAdd = canAdd;
        m_validate = validate;
        m_getName = getName;
        m_rename = canEdit ? rename : null;
        m_canEdit = canEdit;
        m_canChangeCount = canChangeCount;
        m_canReorder = canReorder && (canEdit || displayOrder is not null);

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
            IsVisible = canEdit && canChangeCount,
            Children = { m_add, m_remove }
        };
        var body = new StackPanel
        {
            Spacing = 2,
            Children = { m_rows, tools }
        };
        m_section = m_inspectorControls.CreateInspectorSection(
            title,
            body,
            fullWidth: false,
            headerAction: m_size,
            propertyHeader: true
        );
        m_section.Classes.Add("inspector-collection-section");
        Content = m_section;
        Rebuild();
    }

    AvaloniaInspectorControls.InspectorSection AvaloniaInspectorControls.IInspectorPropertyHeader.propertySection => m_section;

    private void Add()
    {
        T item = m_create(m_items);
        if (m_canAdd?.Invoke(item) == false)
        {
            return;
        }
        int index = m_items.Count;
        m_items.Add(item);
        m_valueOrder.Add(m_nextValueOrder++);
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
        m_valueOrder.RemoveAt(m_selected);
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
        int valueOrder = m_valueOrder[from];
        m_valueOrder.RemoveAt(from);
        m_valueOrder.Insert(to, valueOrder);
        Rebuild();
        if (m_displayOrder is not null && m_identity is not null)
        {
            m_displayOrder.Save(m_items.Select(m_identity));
        }
        else
        {
            Changed();
        }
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
        if (m_displayOrder is null || m_identity is null)
        {
            m_change(m_items);
            return;
        }
        T[] values = Enumerable.Range(0, m_items.Count)
            .OrderBy(index => m_valueOrder[index])
            .Select(index => m_items[index])
            .ToArray();
        m_change(values);
        if (m_displayOrder.hasOrder)
        {
            m_displayOrder.Save(m_items.Select(m_identity));
        }
    }

    private void UpdateTools()
    {
        m_size.Text = m_items.Count.ToString(CultureInfo.InvariantCulture);
        m_add.IsEnabled = m_canEdit && m_canChangeCount && (m_canAdd is null || m_canAdd(m_create(m_items)));
    }

    private Control CreateRow(
        int index,
        string? error = null
    ) {
        string title = Caption();
        TextBlock caption = m_inspectorControls.CreatePropertyLabel(title, title);
        bool canRename = m_rename is not null && m_getName?.Invoke(m_items[index]) is not null;
        var captionHost = new InlineEditableCaption(caption, m_renameGesture) { Focusable = canRename };
        var validation = new TextBlock
        {
            Classes = { "inspector-validation" },
            Text = error,
            IsVisible = error is not null,
            TextWrapping = TextWrapping.Wrap
        };
        var row = new Border { Classes = { "inspector-list-row" } };
        int valueIndex = m_displayOrder is null ? index : m_valueOrder[index];
        Control field = m_draw(valueIndex, caption, m_items[index], value =>
        {
            if (!IsCurrent())
            {
                return;
            }
            // Field editors keep their own input state. Carry forward the name edited in the caption.
            if (m_rename is not null && m_getName?.Invoke(m_items[index]) is { } name)
            {
                value = m_rename(value, name);
            }
            if (Replace(value) is { } invalid)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrent())
                    {
                        m_rows.Children[index] = CreateRow(index, invalid);
                        Select(m_selected);
                    }
                });
            }
        });
        if (!m_canEdit && field is not AvaloniaInspectorControls.IInspectorPropertyHeader)
        {
            field.IsEnabled = false;
        }
        Control? handle = m_canReorder ? CreateHandle(index, caption.Text!) : null;
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("12,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 2
        };
        Control property = m_inspectorControls.CreatePropertyRow(caption, captionHost, field);
        AvaloniaInspectorControls.IInspectorPropertyHeader? header = property as AvaloniaInspectorControls.IInspectorPropertyHeader;
        row.Classes.Set("inspector-list-inline-row", header is null);
        if (handle is not null && header is not null)
        {
            header.propertySection.SetHeaderPrefix(handle);
            Grid.SetColumnSpan(property, 2);
        }
        else
        {
            Grid.SetColumn(property, 1);
            if (handle is not null)
            {
                content.Children.Add(handle);
            }
        }
        Grid.SetColumn(validation, 1);
        Grid.SetRow(validation, 1);
        content.Children.Add(property);
        content.Children.Add(validation);
        row.Child = content;
        row.AddHandler(InputElement.PointerPressedEvent, (
            _,
            _
        ) => Select(index), RoutingStrategies.Bubble, handledEventsToo: true);
        row.GotFocus += (
            _,
            _
        ) => Select(index);
        if (canRename)
        {
            var rename = new MenuItem { Header = "Rename", InputGesture = new KeyGesture(AvaloniaRenameGesture.KEY) };
            rename.Click += (
                _,
                _
            ) => BeginRename();
            captionHost.ContextMenu = new ContextMenu { Items = { rename } };
            captionHost.BindRename(BeginRename);
            caption.AddHandler(InputElement.PointerPressedEvent, (
                _,
                args
            ) =>
            {
                if (args.GetCurrentPoint(caption).Properties.IsLeftButtonPressed)
                {
                    captionHost.Focus();
                }
            }, handledEventsToo: true);
            row.KeyDown += (
                _,
                args
            ) =>
            {
                if (m_renameGesture.Matches(args)
                    && !m_renameGesture.IsEditingSource(args.Source)
                ) {
                    BeginRename();
                    args.Handled = true;
                }
            };
        }
        return row;

        string Caption()
            => m_getName?.Invoke(m_items[index]) is { } name && (m_useEmptyName || name.Length > 0) ? name : $"Element {index}";

        bool IsCurrent() => index < m_rows.Children.Count && ReferenceEquals(m_rows.Children[index], row);

        string? Replace(T value)
        {
            if (m_validate?.Invoke(m_items, index, value) is { } invalid)
            {
                return invalid;
            }
            m_items[index] = value;
            Changed();
            return null;
        }

        void BeginRename()
        {
            if (!IsCurrent() || m_rename is not { } rename)
            {
                return;
            }
            _ = captionHost.BeginEdit(m_getName?.Invoke(m_items[index]) ?? string.Empty, entered =>
            {
                if (!IsCurrent())
                {
                    return "This row has changed.";
                }
                string? invalid = Replace(rename(m_items[index], entered));
                if (invalid is null)
                {
                    captionHost.text = Caption();
                    validation.IsVisible = false;
                    ToolTip.SetTip(caption, captionHost.text);
                    if (handle is not null)
                    {
                        AutomationProperties.SetName(handle, $"Reorder {captionHost.text}");
                    }
                }
                return invalid;
            });
        }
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
            Width = 12,
            Height = 24,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(2, 0)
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
