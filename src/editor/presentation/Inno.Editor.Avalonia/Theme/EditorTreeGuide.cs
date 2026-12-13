using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class EditorTreeGuide : Control
{
    private const double DISCLOSURE_OFFSET = 5;
    private const double DISCLOSURE_CLEARANCE = 2;

    /// <summary>
    /// Observes the current tree theme while drawing row guides.
    /// </summary>
    public EditorTreeGuide()
    {
        ActualThemeVariantChanged += (
            _,
            _
        ) => InvalidateVisual();
        ResourcesChanged += (
            _,
            _
        ) => InvalidateVisual();
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (TemplatedParent is not TreeViewItem row
            || !this.TryFindResource("EditorTreeGuideBrush", ActualThemeVariant, out object? resource) || resource is not IBrush brush
            || !this.TryFindResource("TreeViewItemIndent", ActualThemeVariant, out object? indent) || indent is not double unit
        ) {
            return;
        }
        var pen = new Pen(brush, 1);
        double center = Bounds.Height / 2;
        var disclosureCenter = new Point(row.Level * unit + unit / 2, center);
        if (row.IsExpanded && row.ItemCount > 0)
        {
            Point start = disclosureCenter.WithY(center + DISCLOSURE_OFFSET + DISCLOSURE_CLEARANCE);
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
                             : disclosureCenter.X - DISCLOSURE_OFFSET;
                context.DrawLine(pen, new Point(x, center), new Point(end, center));
            }
            child = parent;
        }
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
