using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class EditorTreeGuide : Control
{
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
        if (TemplatedParent is not TreeViewItem row || guideBrush is not { } brush)
        {
            return;
        }
        var pen = new Pen(brush, 1);
        double unit = indent;
        double center = Bounds.Height / 2;
        if (row.IsExpanded && row.ItemCount > 0)
        {
            var start = new Point(row.Level * unit + unit / 2, center + 5);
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
                double end = row.Level * unit + (row.ItemCount == 0 ? unit - 2 : unit / 2 - 5);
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
