using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class EditorTreeGuide : Control
{
    private const double C_DISCLOSURE_OFFSET = 5;
    private const double C_DISCLOSURE_CLEARANCE = 2;
    private static readonly Geometry COLLAPSED_DISCLOSURE = Geometry.Parse("M 0,-3.5 L 6,0 L 0,3.5 Z");
    private static readonly Geometry EXPANDED_DISCLOSURE = Geometry.Parse("M -3.5,-6 L 3.5,-6 L 0,0 Z");

    [SuppressMessage("InnoStyle", "NM-08", Justification = "Avalonia XAML requires the field name to match disclosureBrush plus Property.")]
    internal static readonly StyledProperty<IBrush?> disclosureBrushProperty = AvaloniaProperty.Register<EditorTreeGuide, IBrush?>(
        nameof(disclosureBrush)
    );

    [SuppressMessage("InnoStyle", "NM-08", Justification = "Avalonia XAML requires the field name to match guideBrush plus Property.")]
    internal static readonly StyledProperty<IBrush?> guideBrushProperty = AvaloniaProperty.Register<EditorTreeGuide, IBrush?>(
        nameof(guideBrush)
    );

    [SuppressMessage("InnoStyle", "NM-08", Justification = "Avalonia XAML requires the field name to match indent plus Property.")]
    internal static readonly StyledProperty<double> indentProperty = AvaloniaProperty.Register<EditorTreeGuide, double>(nameof(indent));

    static EditorTreeGuide()
    {
        AffectsRender<EditorTreeGuide>(disclosureBrushProperty, guideBrushProperty, indentProperty);
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (TemplatedParent is not TreeViewItem row || guideBrush is not { } brush)
        {
            return;
        }
        var pen = new Pen(brush, 1);
        double unit = indent;
        double center = Bounds.Height / 2;
        var disclosureCenter = new Point(row.Level * unit + unit / 2, center);
        if (row.IsExpanded && row.ItemCount > 0)
        {
            Point start = disclosureCenter.WithY(center + C_DISCLOSURE_OFFSET + C_DISCLOSURE_CLEARANCE);
            context.DrawLine(pen, start, start.WithY(Bounds.Height));
        }
        TreeViewItem child = row;
        while (ItemsControl.ItemsControlFromItemContainer(child) is TreeViewItem parent)
        {
            bool currentBranch = ReferenceEquals(child, row);
            bool hasFollowingSibling = parent.IndexFromContainer(child) < parent.ItemCount - 1;
            double x = parent.Level * unit + unit / 2;
            if (currentBranch || hasFollowingSibling)
            {
                context.DrawLine(pen, new Point(x, 0), new Point(x, hasFollowingSibling ? Bounds.Height : center));
            }
            if (currentBranch)
            {
                double end = row.ItemCount == 0
                             ? (row.Level + 1) * unit - 2
                             : disclosureCenter.X - C_DISCLOSURE_OFFSET - (row.IsExpanded ? 0 : C_DISCLOSURE_CLEARANCE);
                context.DrawLine(pen, new Point(x, center), new Point(end, center));
            }
            child = parent;
        }
        if (row.ItemCount > 0 && disclosureBrush is { } fill)
        {
            // Render the disclosure and guides in the same coordinate space before pixel scaling.
            Point origin = row.IsExpanded
                           ? disclosureCenter.WithY(center + C_DISCLOSURE_OFFSET)
                           : disclosureCenter.WithX(disclosureCenter.X - C_DISCLOSURE_OFFSET);
            using (context.PushTransform(Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                context.DrawGeometry(fill, null, row.IsExpanded ? EXPANDED_DISCLOSURE : COLLAPSED_DISCLOSURE);
            }
        }
    }

    internal IBrush? disclosureBrush
    {
        get => GetValue(disclosureBrushProperty);
        set => SetValue(disclosureBrushProperty, value);
    }

    internal IBrush? guideBrush
    {
        get => GetValue(guideBrushProperty);
        set => SetValue(guideBrushProperty, value);
    }

    internal double indent
    {
        get => GetValue(indentProperty);
        set => SetValue(indentProperty, value);
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is TreeViewItem row)
        {
            row.PropertyChanged += OnRowChanged;
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (TemplatedParent is TreeViewItem row)
        {
            row.PropertyChanged -= OnRowChanged;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRowChanged(
        object? sender,
        AvaloniaPropertyChangedEventArgs e
    ) {
        if (e.Property == TreeViewItem.IsExpandedProperty || e.Property == ItemsControl.ItemCountProperty
            || e.Property == TreeViewItem.LevelProperty
        ) {
            InvalidateVisual();
        }
    }
}
