using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaRenderGraphViewer : UserControl
{
    private const int RESOURCE_WIDTH = 240;
    private const int PASS_WIDTH = 138;

    private readonly IEditorModules m_modules;
    private RenderGraphSnapshot? m_snapshot;
    private Button? m_selected;

    internal AvaloniaRenderGraphViewer(IEditorModules modules)
    {
        m_modules = modules;
        InitializeComponent();
        Status.Text = "Capture a frame to inspect pass order and resource access.";
        CaptureButton.Click += OnCapture;
        ShowCulled.IsCheckedChanged += (
            _,
            _
        ) => Present();
        ShowDiagnostics.Click += (
            _,
            _
        ) => ShowDetails(DescribeDiagnostics());
        if (m_modules.TryGet(out EditorRenderingModule? rendering))
        {
            m_snapshot = rendering.graphCapture?.latestGraphCapture;
            Present();
        }
    }

    private async void OnCapture(
        object? sender,
        RoutedEventArgs args
    ) {
        if (!m_modules.TryGet(out EditorRenderingModule? rendering) || rendering.graphCapture is not { } capture)
        {
            Status.Text = "Frame capture is unavailable in this workspace.";
            return;
        }
        CaptureButton.IsEnabled = false;
        Status.Text = "Waiting for the next compiled frame…";
        try
        {
            m_snapshot = await capture.CaptureGraphAsync();
            Present();
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Frame capture canceled.";
        }
        catch (Exception exception)
        {
            Status.Text = "Frame capture failed.";
            ShowDetails(exception.Message);
        }
        finally
        {
            CaptureButton.IsEnabled = true;
        }
    }

    private void Present()
    {
        if (m_snapshot is not { } snapshot)
        {
            return;
        }
        m_selected = null;
        ShowCulled.IsVisible = snapshot.culledPassCount > 0;
        ShowDiagnostics.IsVisible = snapshot.diagnostics.Count > 0;
        ShowDiagnostics.Content = $"Diagnostics ({snapshot.diagnostics.Count})";
        int scheduled = snapshot.passes.Count - snapshot.culledPassCount;
        Status.Text = snapshot.succeeded
                      ? $"Frame {snapshot.frameIndex}  ·  {scheduled} scheduled  ·  {snapshot.culledPassCount} culled"
                      : $"Frame {snapshot.frameIndex}  ·  Compilation failed";
        var matrix = new Grid();
        matrix.ColumnDefinitions.Add(new ColumnDefinition(RESOURCE_WIDTH, GridUnitType.Pixel));
        matrix.RowDefinitions.Add(new RowDefinition(50, GridUnitType.Pixel));
        AddCell(matrix, 0, 0, "Resources", "Resource name / kind", null, "EditorRaisedBrush");
        for (int index = 0; index < snapshot.resources.Count; index++)
        {
            RenderGraphResourceSnapshot resource = snapshot.resources[index];
            matrix.RowDefinitions.Add(new RowDefinition(28, GridUnitType.Pixel));
            string description = DescribeResource(resource);
            AddCell(matrix, index + 1, 0, resource.name, description, description, "EditorInlineBrush");
        }

        int column = 0;
        foreach (RenderGraphPassSnapshot pass in snapshot.passes)
        {
            if (snapshot.succeeded && pass.executionIndex is null && ShowCulled.IsChecked != true)
            {
                continue;
            }
            column++;
            matrix.ColumnDefinitions.Add(new ColumnDefinition(PASS_WIDTH, GridUnitType.Pixel));
            string stage = pass.executionIndex is int order
                           ? $"{order + 1} · {pass.kind}"
                           : snapshot.succeeded ? $"Culled · {pass.kind}" : $"Unscheduled · {pass.kind}";
            string description = DescribePass(snapshot, pass, stage);
            string displayName = pass.name[(pass.name.LastIndexOf('/') + 1)..];
            AddCell(matrix, 0, column, $"{displayName}\n{stage}", description, description, "EditorRaisedBrush");
            foreach (IGrouping<int, RenderGraphResourceUseSnapshot> uses in pass.uses.GroupBy(static use => use.resourceIndex))
            {
                int index = uses.Key;
                if ((uint)index >= (uint)snapshot.resources.Count)
                {
                    continue;
                }
                bool reads = uses.Any(static use => use.reads);
                bool writes = uses.Any(static use => use.writes);
                string label = reads && writes ? "R/W" : writes ? "W" : "R";
                string access = reads && writes ? "Read / Write" : writes ? "Write" : "Read";
                string roles = string.Join(", ", uses.Select(static use => use.kind).Distinct());
                string detail = $"{pass.name}  ·  {access} ({roles})\n{DescribeResource(snapshot.resources[index])}";
                string brush = reads && writes ? "EditorFocusBrush" : writes ? "EditorConsoleWarningBrush" : "EditorGraphVectorBrush";
                AddCell(matrix, index + 1, column, label, detail, detail, foreground: brush);
            }
        }

        MatrixScroll.Content = matrix;
        MatrixScroll.Offset = default;
        ShowDetails(DescribeDiagnostics());
    }

    private string DescribeDiagnostics()
        => m_snapshot is { } snapshot
           ? string.Join("\n", snapshot.diagnostics.Select(static diagnostic => $"{diagnostic.code}  {diagnostic.message}"))
           : string.Empty;

    private void AddCell(
        Grid matrix,
        int row,
        int column,
        string label,
        string tooltip,
        string? description,
        string background = "EditorPanelBrush",
        string foreground = "EditorTextBrush"
    ) {
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(foreground));
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0, 0, 1, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = description is not null,
            Focusable = description is not null
        };
        button.Bind(BackgroundProperty, new DynamicResourceExtension(background));
        button.Bind(BorderBrushProperty, new DynamicResourceExtension("EditorDividerBrush"));
        ToolTip.SetTip(button, tooltip);
        if (description is not null)
        {
            button.Click += (
                _,
                _
            ) =>
            {
                if (m_selected is not null)
                {
                    m_selected.Bind(BackgroundProperty, new DynamicResourceExtension((string)m_selected.Tag!));
                }
                button.Bind(BackgroundProperty, new DynamicResourceExtension("EditorSelectionBrush"));
                m_selected = button;
                ShowDetails(description);
            };
            button.Tag = background;
        }
        Grid.SetRow(button, row);
        Grid.SetColumn(button, column);
        matrix.Children.Add(button);
    }

    private void ShowDetails(string description)
    {
        DetailsBar.IsVisible = !string.IsNullOrWhiteSpace(description);
        Details.Text = description;
    }

    private static string DescribeResource(RenderGraphResourceSnapshot resource)
    {
        string ownership = resource.imported ? "Imported" : "Transient";
        string slot = resource.physicalSlot is int index ? $"  ·  Slot {index}" : string.Empty;
        string shape = resource.texture is { } texture
                       ? $"Texture  ·  {texture.width} × {texture.height}  ·  {texture.format}"
                       : $"Buffer  ·  {resource.buffer?.elementCount} × {resource.buffer?.elementStride} bytes";
        return $"{resource.name}\n{shape}  ·  {ownership}{slot}";
    }

    private static string DescribePass(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot pass,
        string stage
    ) {
        string description = $"{pass.name}\n{stage}  ·  {pass.phase}  ·  {pass.uses.Count} resource accesses";
        foreach (RenderGraphAttachmentSnapshot attachment in pass.attachments)
        {
            int index = attachment.resourceIndex;
            if ((uint)index < (uint)snapshot.resources.Count)
            {
                string target = attachment.isDepth ? "Depth" : $"Color {attachment.slot}";
                description += $"\n{target} · {snapshot.resources[index].name} · {attachment.loadAction} / {attachment.storeAction}";
            }
        }
        return pass.clearsPresentationTarget ? description + "\nClears presentation target" : description;
    }
}
