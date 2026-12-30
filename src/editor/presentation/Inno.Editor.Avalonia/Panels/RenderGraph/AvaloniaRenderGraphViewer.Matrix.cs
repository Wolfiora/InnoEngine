using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Inno.Editor.Annotations;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaRenderGraphViewer
{
    private const int PASS_LABEL_WIDTH = 148;
    private const int PASS_LABEL_HEIGHT = 18;
    private const int PASS_LABEL_ANGLE = -40;
    private const int PASS_ORDER_TOP = 112;
    private const int ROW_HEIGHT = 28;

    private static readonly double PASS_LABEL_ANGLE_RADIANS = PASS_LABEL_ANGLE * Math.PI / 180;
    private static readonly double PASS_LABEL_HORIZONTAL_SCALE = Math.Cos(PASS_LABEL_ANGLE_RADIANS);
    private static readonly double PASS_LABEL_RIGHT_INSET = 1 + Math.Abs(Math.Sin(PASS_LABEL_ANGLE_RADIANS)) * PASS_LABEL_HEIGHT / 2;

    private readonly List<(Button button, GraphSelection target)> m_cells = [];
    private readonly List<Button> m_passLabels = [];

    private void BuildMatrix(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot[] passes,
        int[] resources
    ) {
        m_cells.Clear();
        m_passLabels.Clear();
        Headers.Children.Clear();
        ResourceHeaders.Children.Clear();
        var headings = new Canvas();
        var rows = new StackPanel { Width = Matrix.ColumnDefinitions[0].Width.Value };
        int passWidth = passes.Length <= 5 ? 76 : 49;
        double trailingSpace = passes.Length == 0
                               ? 0
                               : Math.Ceiling(PASS_LABEL_WIDTH * PASS_LABEL_HORIZONTAL_SCALE + PASS_LABEL_RIGHT_INSET - passWidth / 2.0);
        var matrix = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            // The rotated last title can extend past its column when scrolled to the end.
            Margin = new Thickness(0, 0, trailingSpace, 0)
        };
        Headers.Children.Add(headings);
        ResourceHeaders.Children.Add(rows);
        MatrixScroll.Content = matrix;

        IReadOnlyDictionary<string, string> resourceLabels = ShortNames(snapshot.resources.Select(static resource => resource.name));
        IReadOnlyDictionary<string, string> passLabels = ShortNames(snapshot.passes.Select(static pass => pass.name));
        var visibleRows = new Dictionary<int, int>(resources.Length);
        for (int row = 0; row < resources.Length; row++)
        {
            int index = resources[row];
            visibleRows.Add(index, row);
            RenderGraphResourceSnapshot resource = snapshot.resources[index];
            rows.Children.Add(ResourceHeader(resource, resourceLabels[resource.name], index));
            matrix.RowDefinitions.Add(new RowDefinition(ROW_HEIGHT, GridUnitType.Pixel));
        }

        RenderGraphResourceUseSnapshot[][][] uses = passes
            .Select(static pass => pass.uses.GroupBy(static use => use.resourceIndex).Select(static group => group.ToArray()).ToArray())
            .ToArray();
        DrawAccessSpans(matrix, passes, uses, visibleRows, passWidth);
        for (int column = 0; column < passes.Length; column++)
        {
            RenderGraphPassSnapshot pass = passes[column];
            AddPassHeader(headings, snapshot, pass, passLabels[pass.name], column * passWidth, passWidth);
            matrix.ColumnDefinitions.Add(new ColumnDefinition(passWidth, GridUnitType.Pixel));
            foreach (RenderGraphResourceUseSnapshot[] access in uses[column])
            {
                int index = access[0].resourceIndex;
                if (visibleRows.TryGetValue(index, out int row))
                {
                    Place(matrix, AccessCell(snapshot, pass, index, access), row, column);
                }
            }
        }
        if (passes.Length == 0)
        {
            var empty = new TextBlock { Text = "No matching passes", Margin = new Thickness(9, 0) };
            empty.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("EditorSecondaryTextBrush"));
            Canvas.SetTop(empty, 108);
            headings.Children.Add(empty);
        }
        AddMatrixRules(matrix, passes.Length, resources.Length);
    }

    private void AddPassHeader(
        Canvas headings,
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot pass,
        string title,
        int x,
        int width
    ) {
        string state = pass.executionIndex is int executionIndex
                       ? $"#{executionIndex + 1} · {pass.kind}"
                       : snapshot.succeeded ? $"Culled · {pass.kind}" : $"Unscheduled · {pass.kind}";
        string tooltip = $"{pass.name}\n{state}";
        var target = new GraphSelection(pass, null);
        Button label = CreateCell(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis }, tooltip, target);
        label.Classes.Add("pass-header");
        label.Width = PASS_LABEL_WIDTH;
        label.Height = PASS_LABEL_HEIGHT;
        label.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        label.RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative);
        label.RenderTransform = new RotateTransform(PASS_LABEL_ANGLE);
        // Anchor the text's leading edge above the center of the order cell.
        Canvas.SetLeft(label, x + width / 2.0);
        Canvas.SetTop(label, PASS_ORDER_TOP - PASS_LABEL_HEIGHT);
        headings.Children.Add(label);
        m_passLabels.Add(label);

        string orderText = pass.executionIndex is int order ? (order + 1).ToString() : snapshot.succeeded ? "×" : "–";
        Button orderCell = CreateCell(orderText, tooltip, target);
        orderCell.Classes.Add("pass-header");
        orderCell.Focusable = false;
        orderCell.Width = width - 4;
        orderCell.Height = 19;
        Canvas.SetLeft(orderCell, x + 2);
        Canvas.SetTop(orderCell, PASS_ORDER_TOP);
        headings.Children.Add(orderCell);
    }

    private void UpdatePassLabelWidths()
    {
        double right = Headers.Bounds.Width + MatrixScroll.Offset.X;
        foreach (Button label in m_passLabels)
        {
            double available = (right - Canvas.GetLeft(label) - PASS_LABEL_RIGHT_INSET) / PASS_LABEL_HORIZONTAL_SCALE;
            label.Width = Math.Clamp(Math.Floor(available), 0, PASS_LABEL_WIDTH);
        }
    }

    private Control ResourceHeader(
        RenderGraphResourceSnapshot resource,
        string title,
        int index
    ) {
        string kind = resource.texture is not null ? "Texture" : "Buffer";
        string scope = resource.imported ? "Imported" : "Transient";
        var label = new EditorIconText { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
        TextBlock glyph = EditorIcon.Create(EditorIcon.Resolve(resource.texture is not null ? IconIDs.IMAGE : IconIDs.DATA));
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var content = new DockPanel { LastChildFill = true };
        glyph.Margin = new Thickness(0, 0, 7, 0);
        content.Children.Add(glyph);
        content.Children.Add(label);
        Button cell = CreateCell(content, $"{resource.name}\n{scope} {kind.ToLowerInvariant()}", new GraphSelection(null, index));
        cell.Height = ROW_HEIGHT;
        cell.HorizontalAlignment = HorizontalAlignment.Stretch;
        cell.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        cell.Padding = new Thickness(8, 0);
        return cell;
    }

    private Button AccessCell(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot pass,
        int index,
        RenderGraphResourceUseSnapshot[] access
    ) {
        bool read = access.Any(static use => use.reads);
        bool write = access.Any(static use => use.writes);
        var mark = new Border
        {
            Classes = { "access-mark", read && write ? "read-write" : write ? "write" : "read" },
            Child = new TextBlock { Text = read && write ? "RW" : write ? "W" : "R" }
        };
        string tooltip = $"{pass.name}\n{snapshot.resources[index].name} · {AccessLabel(read, write)}";
        Button cell = CreateCell(mark, tooltip, new GraphSelection(pass, index));
        cell.HorizontalAlignment = HorizontalAlignment.Stretch;
        cell.VerticalAlignment = VerticalAlignment.Stretch;
        cell.Margin = new Thickness(1);
        return cell;
    }

    private Button CreateCell(
        object content,
        string tooltip,
        GraphSelection target
    ) {
        var button = new Button
        {
            Classes = { "graph-cell" },
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip.Replace('\n', ' '));
        button.Click += (
            _,
            _
        ) => Select(target);
        m_cells.Add((button, target));
        return button;
    }

    private void Select(GraphSelection? selection)
    {
        m_selection = selection;
        UpdateSelection();
        if (selection is { } value && m_snapshot is { } snapshot)
        {
            PresentDetails(snapshot, value);
        }
        else
        {
            DetailsPane.IsVisible = false;
            Details.Children.Clear();
        }
    }

    private void UpdateSelection()
    {
        GraphSelection? selection = m_selection;
        HashSet<int> resources = selection?.resource is int resourceIndex
                                 ? [resourceIndex]
                                 : selection?.pass?.uses.Select(static use => use.resourceIndex).ToHashSet() ?? [];
        HashSet<RenderGraphPassSnapshot> passes = m_snapshot?.passes
            .Where(pass => pass.uses.Any(use => resources.Contains(use.resourceIndex)))
            .ToHashSet() ?? [];
        foreach ((Button button, GraphSelection target) in m_cells)
        {
            bool selected = selection == target;
            bool isRelated = selection is { } active && (
                (active.pass is not null && target.pass == active.pass)
                || (target.resource is int resource && resources.Contains(resource))
                || (target.pass is { } pass && target.resource is null && passes.Contains(pass))
            );
            button.Classes.Set("selected", selected);
            button.Classes.Set("related", isRelated && !selected);
        }
    }

    private static void DrawAccessSpans(
        Grid matrix,
        RenderGraphPassSnapshot[] passes,
        RenderGraphResourceUseSnapshot[][][] uses,
        Dictionary<int, int> visibleRows,
        int passWidth
    ) {
        var spans = new Dictionary<int, (int first, int last)>();
        for (int column = 0; column < passes.Length; column++)
        {
            if (passes[column].executionIndex is null)
            {
                continue;
            }
            foreach (RenderGraphResourceUseSnapshot[] access in uses[column])
            {
                int resource = access[0].resourceIndex;
                spans[resource] = spans.TryGetValue(resource, out (int first, int last) span) ? (span.first, column) : (column, column);
            }
        }
        foreach ((int index, (int first, int last)) in spans)
        {
            if (last == first || !visibleRows.TryGetValue(index, out int row))
            {
                continue;
            }
            var span = new Border
            {
                Height = 3,
                Margin = new Thickness(passWidth / 2.0, 0),
                CornerRadius = new CornerRadius(1),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            span.Bind(BackgroundProperty, new DynamicResourceExtension("EditorTreeGuideBrush"));
            Grid.SetColumnSpan(span, last - first + 1);
            Place(matrix, span, row, first);
        }
    }

    private static void AddMatrixRules(
        Grid matrix,
        int columns,
        int rows
    ) {
        if (columns == 0 || rows == 0)
        {
            return;
        }
        for (int row = 0; row < rows; row++)
        {
            var rule = new Border
            {
                Classes = { "matrix-rule" },
                BorderThickness = new Thickness(0, 0, 0, 1),
                IsHitTestVisible = false
            };
            Grid.SetColumnSpan(rule, columns);
            Place(matrix, rule, row, 0);
        }
        for (int column = 0; column < columns; column++)
        {
            var rule = new Border
            {
                Classes = { "matrix-rule" },
                BorderThickness = new Thickness(0, 0, 1, 0),
                IsHitTestVisible = false
            };
            Grid.SetRowSpan(rule, rows);
            Place(matrix, rule, 0, column);
        }
    }

    private static void Place(
        Grid grid,
        Control child,
        int row,
        int column
    ) {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static string AccessLabel(
        bool reads,
        bool writes
    ) => reads && writes ? "Read and write" : writes ? "Write" : "Read";

    private static Dictionary<string, string> ShortNames(IEnumerable<string> names)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (IGrouping<string, string> group in names.Distinct(StringComparer.Ordinal).GroupBy(LeafName, StringComparer.Ordinal))
        {
            bool unique = group.Count() == 1;
            foreach (string name in group)
            {
                int separator = name.LastIndexOf('/');
                result.Add(name, unique || separator < 0 ? group.Key : $"{group.Key} · {name[..separator]}");
            }
        }
        return result;
    }

    private static string LeafName(string name)
    {
        int separator = name.LastIndexOf('/');
        return separator < name.Length - 1 ? name[(separator + 1)..] : name;
    }
}
