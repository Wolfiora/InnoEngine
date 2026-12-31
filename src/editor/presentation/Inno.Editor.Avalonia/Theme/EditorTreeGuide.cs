using System;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class EditorTreeGuide : Control
{
    private const double DISCLOSURE_SIDE = 10;
    private const double DISCLOSURE_CLEARANCE = 2;

    private static readonly double DISCLOSURE_ALTITUDE = DISCLOSURE_SIDE * Math.Sqrt(3) / 2;

    [SuppressMessage("InnoStyle", "NM-08", Justification = "Avalonia XAML requires the field name to match guideBrush plus Property.")]
    internal static readonly StyledProperty<IBrush?> guideBrushProperty = AvaloniaProperty.Register<EditorTreeGuide, IBrush?>(
        nameof(guideBrush)
    );

    [SuppressMessage("InnoStyle", "NM-08", Justification = "Avalonia XAML requires the field name to match indent plus Property.")]
    internal static readonly StyledProperty<double> indentProperty = AvaloniaProperty.Register<EditorTreeGuide, double>(nameof(indent));

    static EditorTreeGuide()
    {
        AffectsRender<EditorTreeGuide>(guideBrushProperty, indentProperty);
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (guideBrush is not { } brush)
        {
            return;
        }
        var pen = new Pen(brush, 1);
        double unit = indent;
        double center = Bounds.Height / 2;
        if (DataContext is AvaloniaHierarchy.Node node)
        {
            double end = (node.level + 1) * unit - 2;
            if (node.hasChildren)
            {
                double axis = (node.level + 0.5) * unit;
                end = axis - DISCLOSURE_ALTITUDE / 2;
                if (node.expanded)
                {
                    var start = new Point(axis, center + DISCLOSURE_ALTITUDE / 2 + DISCLOSURE_CLEARANCE);
                    context.DrawLine(pen, start, start.WithY(Bounds.Height));
                }
            }
            for (AvaloniaHierarchy.Node branch = node; branch.parent is { } parent; branch = parent)
            {
                double x = (parent.level + 0.5) * unit;
                bool continues = parent.children![^1] != branch;
                if (continues || branch == node)
                {
                    context.DrawLine(pen, new Point(x, 0), new Point(x, continues ? Bounds.Height : center));
                }
                if (branch == node)
                {
                    context.DrawLine(pen, new Point(x, center), new Point(end, center));
                }
            }
            return;
        }
        if (TemplatedParent is not TreeViewItem row)
        {
            return;
        }
        var disclosureCenter = new Point(row.Level * unit + unit / 2, center);
        if (row.IsExpanded && row.ItemCount > 0)
        {
            Point start = disclosureCenter.WithY(center + DISCLOSURE_ALTITUDE / 2 + DISCLOSURE_CLEARANCE);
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
                             : disclosureCenter.X - DISCLOSURE_ALTITUDE / 2;
                context.DrawLine(pen, new Point(x, center), new Point(end, center));
            }
            child = parent;
        }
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

    internal static StreamGeometry CreateDisclosure(bool expanded)
    {
        var triangle = new StreamGeometry();
        using StreamGeometryContext path = triangle.Open();
        path.BeginFigure(default, true);
        path.LineTo(expanded ? new Point(DISCLOSURE_SIDE, 0) : new Point(0, DISCLOSURE_SIDE));
        path.LineTo(
            expanded
            ? new Point(DISCLOSURE_SIDE / 2, DISCLOSURE_ALTITUDE)
            : new Point(DISCLOSURE_ALTITUDE, DISCLOSURE_SIDE / 2)
        );
        path.EndFigure(true);
        return triangle;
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
