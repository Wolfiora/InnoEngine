using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Creates shared presentation controls for Inspector and Settings content.
/// </summary>
public sealed class AvaloniaInspectorControls
{
    internal const string LABEL_SCOPE = "inspector-label-scope";
    private const double DEFAULT_LABEL_FRACTION = 0.4;
    private const double DIVIDER_WIDTH = 8;
    private const double MINIMUM_LABEL_WIDTH = 72;

    private static readonly AttachedProperty<double> LABEL_FRACTION_PROPERTY = AvaloniaProperty.RegisterAttached<Control, double>(
        "LabelFraction",
        typeof(PropertyRow),
        DEFAULT_LABEL_FRACTION,
        inherits: true
    );

    private readonly Grid m_header = new()
    {
        Classes = { "inspector-section", "inspector-component-header" }
    };

    private readonly bool m_fullWidth;

    private AvaloniaInspectorControls(bool fullWidth)
    {
        m_fullWidth = fullWidth;
    }

    /// <summary>
    /// Places an existing field beside a shared Inspector label without changing its editing behavior.
    /// </summary>
    /// <typeparam name="TView">
    /// The Avalonia view base type, normally Control.
    /// </typeparam>
    /// <param name="title">
    /// The visible field label.
    /// </param>
    /// <param name="field">
    /// The unparented field control.
    /// </param>
    /// <param name="tooltip">
    /// Optional explanatory text.
    /// </param>
    /// <returns>
    /// A responsive Inspector property row.
    /// </returns>
    public static TView CreateRow<TView>(
        string title,
        TView field,
        string tooltip = ""
    ) where TView : class => RequireView<TView>(CreatePropertyRow(title, RequireView<Control>(field), tooltip));

    /// <summary>
    /// Creates an inset help box for Inspector guidance or diagnostics.
    /// </summary>
    /// <typeparam name="TView">
    /// The Avalonia view base type, normally Control.
    /// </typeparam>
    /// <param name="message">
    /// The help text.
    /// </param>
    /// <returns>
    /// An unparented Inspector help box.
    /// </returns>
    public static TView CreateHelpBox<TView>(string message)
        where TView : class => RequireView<TView>(new Border
        {
            Classes = { "inspector-help-box" },
            Child = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
        });

    /// <summary>
    /// Wraps content in a keyboard-accessible Inspector foldout.
    /// </summary>
    /// <typeparam name="TView">
    /// The Avalonia view base type, normally Control.
    /// </typeparam>
    /// <param name="title">
    /// The foldout title.
    /// </param>
    /// <param name="body">
    /// The unparented foldout content.
    /// </param>
    /// <param name="tooltip">
    /// Optional explanatory text.
    /// </param>
    /// <param name="expanded">
    /// Whether the content starts expanded.
    /// </param>
    /// <param name="expansionChanged">
    /// An optional callback for the owner to remember the expansion state.
    /// </param>
    /// <returns>
    /// An Inspector foldout containing the supplied body.
    /// </returns>
    public static TView CreateSection<TView>(
        string title,
        TView body,
        string tooltip = "",
        bool expanded = true,
        Action<bool>? expansionChanged = null
    ) where TView : class
        => RequireView<TView>(
            CreateInspectorSection(title, RequireView<Control>(body), tooltip, expanded, expansionChanged, fullWidth: false)
        );

    internal static TextBlock CreatePropertyLabel(
        string title,
        string tooltip
    ) {
        var label = new TextBlock
        {
            Classes = { "inspector-property-label" },
            Text = title,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(label, tooltip.Length == 0 ? title : tooltip);
        return label;
    }

    internal static Control CreatePropertyRow(
        TextBlock label,
        Control caption,
        Control field
    ) {
        ArgumentNullException.ThrowIfNull(field);
        if (field is IInspectorPropertyHeader property)
        {
            property.propertySection.SetCaption(label, caption);
            return field;
        }
        if (field is TextBox or ComboBox or NumericUpDown or CheckBox)
        {
            field.Classes.Add("inspector-input");
        }
        if (field is NumericUpDown number)
        {
            number.ShowButtonSpinner = false;
            if (!number.IsReadOnly)
            {
                BindSpinnerlessNumber(label, number);
            }
        }
        return new PropertyRow(caption, field);
    }

    internal static Control CreatePropertyRow(
        string title,
        Control field,
        string tooltip = "",
        Action<TextBlock>? configureLabel = null
    ) {
        TextBlock label = CreatePropertyLabel(title, tooltip);
        Control row = CreatePropertyRow(label, label, field);
        configureLabel?.Invoke(label);
        return row;
    }

    internal static Control CreateDocumentHeading(
        string title,
        Control? action = null
    ) {
        var heading = new TextBlock { Text = title, Classes = { "document-inspector-heading" } };
        return action is null ? heading : new WrapPanel
        {
            Classes = { "document-inspector-heading-row" },
            Children = { heading, action }
        };
    }

    internal static InspectorSection CreateInspectorSection(
        string title,
        Control body,
        string tooltip = "",
        bool expanded = true,
        Action<bool>? expansionChanged = null,
        MenuFlyout? menu = null,
        Control? headerAction = null,
        Control? icon = null,
        Control? enabledToggle = null,
        bool fullWidth = true,
        bool propertyHeader = false,
        bool propertyGroup = false
    ) {
        ArgumentNullException.ThrowIfNull(body);
        var controls = new AvaloniaInspectorControls(fullWidth);
        Grid header = controls.m_header;
        var disclosure = new ToggleButton { Classes = { "editor-section-disclosure" }, IsChecked = expanded };
        AutomationProperties.SetName(disclosure, title);
        var collapse = new MenuItem { Header = expanded ? "Collapse" : "Expand" };
        collapse.Click += (
            _,
            _
        ) => disclosure.IsChecked = disclosure.IsChecked != true;
        menu ??= new MenuFlyout();
        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(collapse);
        var more = new Button
        {
            Classes = { "inspector-more" },
            Content = EditorIcon.Create(EditorIcon.MORE),
            Flyout = menu
        };
        AutomationProperties.SetName(more, $"{title} menu");

        TextBlock label;
        if (propertyHeader)
        {
            header.Classes.Add("inspector-property-header");
            disclosure.Classes.Add("inspector-property-foldout");
            label = CreatePropertyLabel(title, tooltip);
            disclosure.Content = label;
            controls.AddCell(disclosure, GridLength.Star);
        }
        else
        {
            label = new EditorIconText
            {
                Classes = { "inspector-section-title" },
                Text = title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(label, tooltip.Length == 0 ? title : tooltip);
            label.PointerPressed += (
                _,
                args
            ) =>
            {
                if (args.GetCurrentPoint(label).Properties.IsLeftButtonPressed)
                {
                    disclosure.IsChecked = disclosure.IsChecked != true;
                }
            };
            controls.AddCell(disclosure, new GridLength(18));
            controls.AddCell(icon, GridLength.Auto);
            controls.AddCell(enabledToggle, GridLength.Auto);
            controls.AddCell(propertyGroup ? WithGroupRule(label) : label, GridLength.Star);
        }
        headerAction?.Classes.Add("inspector-section-action");
        StackPanel? propertyActions = null;
        if (propertyHeader)
        {
            propertyActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            if (headerAction is not null)
            {
                propertyActions.Children.Add(headerAction);
                propertyActions.Children.Add(more);
            }
            controls.AddCell(propertyActions, GridLength.Auto);
        }
        else
        {
            controls.AddCell(headerAction, GridLength.Auto);
            controls.AddCell(more, GridLength.Auto);
        }
        body.IsVisible = expanded;
        label.Classes.Add("inspector-foldout-title");
        label.Classes.Set("expanded", expanded);
        var sectionBody = new Border { Classes = { "inspector-section-body" }, Child = body };
        sectionBody.Classes.Set("inspector-property-body", propertyHeader);
        if (propertyGroup)
        {
            header.Classes.Add("inspector-property-header");
            sectionBody.Classes.Remove("inspector-section-body");
            sectionBody.Classes.Add("inspector-group-body");
        }
        sectionBody.Bind(Visual.IsVisibleProperty, body.GetObservable(Visual.IsVisibleProperty));
        Grid.SetRow(sectionBody, 1);
        disclosure.IsCheckedChanged += (
            _,
            _
        ) =>
        {
            body.IsVisible = disclosure.IsChecked == true;
            label.Classes.Set("expanded", body.IsVisible);
            collapse.Header = body.IsVisible ? "Collapse" : "Expand";
            expansionChanged?.Invoke(body.IsVisible);
        };
        var section = new InspectorSection(header, disclosure, propertyActions, sectionBody, propertyGroup);
        if (fullWidth)
        {
            section.Children.Insert(0, new Border { Classes = { "inspector-component-band" }, IsHitTestVisible = false });
            header.Classes.Add("inspector-component-band-content");
        }
        return section;
    }

    internal static Grid CreatePropertyGroup(
        Control caption,
        StackPanel fields
    ) {
        var body = new Border { Classes = { "inspector-group-body" }, Child = fields };
        Grid.SetRow(body, 1);
        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Children = { CreateGroupHeader(WithGroupRule(caption), body), body }
        };
    }

    internal static MenuItem CreateSectionCommand(
        string title,
        Action execute
    ) {
        var item = new MenuItem { Header = title };
        item.Click += (
            _,
            _
        ) => execute();
        return item;
    }

    internal static void BindNumericLabel(
        TextBlock label,
        Func<decimal?> readValue,
        Action<decimal, double> update,
        Action<bool> finish
    ) {
        label.Focusable = true;
        label.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        IPointer? pointer = null;
        double startX = 0;
        double distance = 0;
        decimal initial = 0;
        label.PointerPressed += (
            _,
            args
        ) =>
        {
            if (pointer is not null || !args.GetCurrentPoint(label).Properties.IsLeftButtonPressed
                || readValue() is not decimal value
            ) {
                return;
            }
            initial = value;
            startX = args.GetPosition(label).X;
            distance = 0;
            pointer = args.Pointer;
            label.Focus();
            pointer.Capture(label);
            args.Handled = true;
        };
        label.PointerMoved += (
            _,
            args
        ) =>
        {
            if (pointer != args.Pointer)
            {
                return;
            }
            double x = args.GetPosition(label).X;
            distance += (x - startX) * (args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1);
            startX = x;
            update(initial, distance);
            args.Handled = true;
        };
        label.PointerReleased += (
            _,
            args
        ) =>
        {
            if (pointer == args.Pointer)
            {
                pointer = null;
                args.Pointer.Capture(null);
                finish(false);
                args.Handled = true;
            }
        };
        label.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Escape && pointer is not null)
            {
                pointer.Capture(null);
                args.Handled = true;
            }
        };
        label.PointerCaptureLost += (
            _,
            _
        ) =>
        {
            if (pointer is not null)
            {
                pointer = null;
                finish(true);
            }
        };
    }

    internal static decimal ClampNumericOffset(
        decimal initial,
        decimal offset,
        decimal minimum,
        decimal maximum
    ) {
        try
        {
            return Math.Clamp(initial + offset, minimum, maximum);
        }
        catch (OverflowException)
        {
            return offset > 0 ? maximum : minimum;
        }
    }

    private void AddCell(
        Control? control,
        GridLength width
    ) {
        if (control is null && m_fullWidth)
        {
            return;
        }
        int column = m_header.ColumnDefinitions.Count;
        m_header.ColumnDefinitions.Add(new ColumnDefinition(width));
        if (control is not null)
        {
            Grid.SetColumn(control, column);
            m_header.Children.Add(control);
        }
    }

    private static DockPanel WithGroupRule(Control caption)
    {
        var rule = new Border { Classes = { "inspector-group-rule" }, IsHitTestVisible = false };
        return new DockPanel { Children = { caption, rule } };
    }

    private static Grid CreateGroupHeader(
        Control header,
        Border body
    ) {
        var frame = new Grid { ColumnDefinitions = new ColumnDefinitions("6,*,6"), RowDefinitions = new RowDefinitions("*,*") };
        Grid.SetColumn(header, 1);
        Grid.SetRowSpan(header, 2);
        frame.Children.Add(header);
        foreach (int column in new[] { 0, 2 })
        {
            var corner = new Border
            {
                Classes = { "inspector-group-corner" },
                BorderThickness = column == 0 ? new Thickness(1, 1, 0, 0) : new Thickness(0, 1, 1, 0),
                IsHitTestVisible = false
            };
            corner.Bind(Visual.IsVisibleProperty, body.GetObservable(Visual.IsVisibleProperty));
            Grid.SetColumn(corner, column);
            Grid.SetRow(corner, 1);
            frame.Children.Add(corner);
        }
        return frame;
    }

    private static void BindSpinnerlessNumber(
        TextBlock label,
        NumericUpDown number
    ) {
        decimal? next = null;
        BindNumericLabel(
            label,
            () => number.IsEnabled && !number.IsReadOnly ? number.Value : null,
            (
                initial,
                distance
            ) =>
            {
                decimal steps = (decimal)distance;
                if (number.Increment == decimal.Truncate(number.Increment))
                {
                    steps = decimal.Truncate(steps);
                }
                next = ClampNumericOffset(initial, steps * number.Increment, number.Minimum, number.Maximum);
            },
            cancel =>
            {
                decimal? pending = next;
                next = null;
                if (!cancel && pending is decimal value)
                {
                    number.SetCurrentValue(NumericUpDown.ValueProperty, value);
                }
            }
        );
    }

    private static TView RequireView<TView>(object? view)
        where TView : class
            => view as TView ?? throw new ArgumentException("The requested Inspector view type is not supported.");

    /// <summary>
    /// Lays out a caption beside a field and aligns it with the field's first row.
    /// Derived grids assign the caption and field to their columns before layout.
    /// </summary>
    internal class FieldRow : Grid
    {
        internal FieldRow(
            Control label,
            Control field
        ) {
            this.label = label;
            this.field = field;
            Children.Add(label);
            Children.Add(field);
        }

        /// <summary>
        /// Gets the caption arranged beside the field.
        /// </summary>
        protected Control label { get; }

        /// <summary>
        /// Gets the control that determines the caption's first-row alignment.
        /// </summary>
        protected Control field { get; }

        /// <summary>
        /// Arranges the field and aligns its caption with the first field row where possible.
        /// </summary>
        /// <param name="finalSize">
        /// The layout slot assigned to this grid.
        /// </param>
        /// <returns>
        /// The size arranged by the grid.
        /// </returns>
        protected override Size ArrangeOverride(Size finalSize)
        {
            Size arranged = base.ArrangeOverride(finalSize);
            if (GetRow(field) == GetRow(label) && FirstFieldRowHeight(field) is double height
                && LayoutInformation.GetPreviousArrangeBounds(label) is { } slot
            ) {
                label.Arrange(new Rect(slot.X, field.Bounds.Y, slot.Width, Math.Max(height, label.DesiredSize.Height)));
            }
            return arranged;
        }

        private static double? FirstFieldRowHeight(Control field)
        {
            // These containers expose the first row through their direct layout slots.
            Panel? rows = field switch
            {
                StackPanel { Orientation: Orientation.Vertical } stack => stack,
                WrapPanel { Orientation: Orientation.Horizontal } wrap => wrap,
                _ => null
            };
            if (rows?.Children.FirstOrDefault(static child => child.IsVisible) is { } first)
            {
                return LayoutInformation.GetPreviousArrangeBounds(first)?.Height;
            }
            return field is TextBlock { TextWrapping: not TextWrapping.NoWrap } text
                   && text.TextLayout.TextLines.FirstOrDefault() is { } firstLine
                   ? text.Padding.Top + firstLine.Height
                   : null;
        }
    }

    internal sealed class InspectorSection : Grid, IInspectorPropertyHeader
    {
        private readonly Grid m_header;
        private readonly ToggleButton m_disclosure;
        private readonly StackPanel? m_propertyActions;
        private readonly Border m_body;

        internal InspectorSection(
            Grid header,
            ToggleButton disclosure,
            StackPanel? propertyActions,
            Border body,
            bool propertyGroup
        ) {
            m_header = header;
            m_disclosure = disclosure;
            m_propertyActions = propertyActions;
            m_body = body;
            RowDefinitions = new RowDefinitions("Auto,Auto");
            Children.Add(propertyGroup ? CreateGroupHeader(header, body) : header);
            Children.Add(body);
        }

        InspectorSection IInspectorPropertyHeader.propertySection => this;

        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(Grid);

        internal void AddHeaderAction(Control action) => m_propertyActions?.Children.Insert(0, action);

        internal void SetHeaderPrefix(Control prefix)
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*");
            ColumnSpacing = 2;
            SetColumn(m_header, 1);
            SetColumn(m_body, 1);
            prefix.VerticalAlignment = VerticalAlignment.Center;
            Children.Insert(0, prefix);
        }

        internal void SetCaption(
            TextBlock label,
            Control caption
        ) {
            m_disclosure.Bind(AutomationProperties.NameProperty, label.GetObservable(TextBlock.TextProperty));
            if (!caption.Focusable)
            {
                m_disclosure.Content = caption;
                return;
            }
            m_disclosure.Content = null;
            m_header.Children.Remove(m_disclosure);
            var prefix = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("16,*"),
                Children = { m_disclosure, caption }
            };
            SetColumn(caption, 1);
            m_header.Children.Insert(0, prefix);
        }
    }

    internal interface IInspectorPropertyHeader
    {
        /// <summary>
        /// Gets the section that owns the field's foldout and child layout.
        /// </summary>
        InspectorSection propertySection { get; }
    }

    internal sealed class MultiField : Grid
    {
        private const double MINIMUM_MEMBER_WIDTH = 64;

        internal double minimumInlineWidth
            => ColumnDefinitions.Count * MINIMUM_MEMBER_WIDTH + Math.Max(0, ColumnDefinitions.Count - 1) * ColumnSpacing;
    }

    private sealed class PropertyRow : FieldRow
    {
        private const double CHILD_INDENT = 15;
        private const double MINIMUM_NUMBER_WIDTH = 108;

        private readonly Border m_divider = new()
        {
            Classes = { "inspector-label-divider" },
            Cursor = new Cursor(StandardCursorType.SizeWestEast)
        };

        internal PropertyRow(
            Control label,
            Control field
        ) : base(label, field)
        {
            Classes.Add("inspector-property-row");
            ColumnDefinitions = new ColumnDefinitions("2*,8,3*");
            if (field is MultiField or NumericUpDown)
            {
                RowDefinitions = new RowDefinitions("Auto,Auto");
            }
            SetColumn(m_divider, 1);
            SetColumn(field, 2);
            Children.Insert(1, m_divider);
            SizeChanged += (
                _,
                args
            ) => ArrangeColumns(args.NewSize.Width);
            m_divider.PointerPressed += BeginResize;
            m_divider.PointerMoved += Resize;
            m_divider.PointerReleased += EndResize;
        }

        /// <inheritdoc/>
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == LABEL_FRACTION_PROPERTY)
            {
                ArrangeColumns(Bounds.Width);
            }
        }

        private void ArrangeColumns(double width)
        {
            double fraction = GetValue(LABEL_FRACTION_PROPERTY);
            double contentWidth = Math.Max(0, width - DIVIDER_WIDTH);
            double minimumLabelWidth = Math.Min(contentWidth / 2, MINIMUM_LABEL_WIDTH);
            ColumnDefinitions[0].MinWidth = minimumLabelWidth;
            ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
            ColumnDefinitions[2].Width = new GridLength(1 - fraction, GridUnitType.Star);
            if (field is MultiField or NumericUpDown)
            {
                double minimum = field is MultiField multi ? multi.minimumInlineWidth : MINIMUM_NUMBER_WIDTH;
                double inlineWidth = contentWidth - Math.Max(contentWidth * fraction, minimumLabelWidth);
                bool compact = width > 0 && inlineWidth < minimum;
                SetRow(field, compact ? 1 : 0);
                SetColumn(field, compact ? 0 : 2);
                SetColumnSpan(field, compact ? 3 : 1);
                SetColumnSpan(label, compact ? 3 : 1);
                field.Margin = compact && field is MultiField ? new Thickness(CHILD_INDENT, 0, 0, 0) : default;
                m_divider.IsVisible = !compact;
                RowSpacing = compact ? 2 : 0;
            }
        }

        private void BeginResize(
            object? sender,
            PointerPressedEventArgs args
        ) {
            if (args.GetCurrentPoint(m_divider).Properties.IsLeftButtonPressed)
            {
                args.Pointer.Capture(m_divider);
                args.Handled = true;
            }
        }

        private void Resize(
            object? sender,
            PointerEventArgs args
        ) {
            if (args.Pointer.Captured != m_divider || Bounds.Width <= DIVIDER_WIDTH)
            {
                return;
            }
            Control scope = this.GetVisualAncestors()
                .OfType<Control>()
                .FirstOrDefault(static ancestor => ancestor.Classes.Contains(LABEL_SCOPE)) ?? this;
            double fraction = Math.Clamp(args.GetPosition(this).X / (Bounds.Width - DIVIDER_WIDTH), 0.25, 0.6);
            scope.SetValue(LABEL_FRACTION_PROPERTY, fraction);
            args.Handled = true;
        }

        private void EndResize(
            object? sender,
            PointerReleasedEventArgs args
        ) {
            if (args.Pointer.Captured == m_divider)
            {
                args.Pointer.Capture(null);
                args.Handled = true;
            }
        }
    }
}
