using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaRenderGraphViewer : UserControl
{
    private readonly IEditorActions m_actions;
    private readonly IEditorQueries m_queries;
    private RenderGraphSnapshot? m_snapshot;
    private GraphSelection? m_selection;

    internal AvaloniaRenderGraphViewer(
        IEditorActions actions,
        IEditorQueries queries
    ) {
        m_actions = actions;
        m_queries = queries;
        InitializeComponent();
        CaptureButton.Click += OnCapture;
        PassFilter.SelectionChanged += OnFilterChanged;
        ResourceFilter.SelectionChanged += OnFilterChanged;
        Search.TextChanged += OnFilterChanged;
        ShowCulled.IsCheckedChanged += OnFilterChanged;
        ShowDiagnostics.Click += OnShowDiagnostics;
        CloseDetails.Click += OnCloseDetails;
        ClearFilters.Click += OnClearFilters;
        MatrixScroll.ScrollChanged += OnMatrixScrolled;
        Headers.SizeChanged += (
            _,
            _
        ) => UpdatePassLabelWidths();
        Workspace.SizeChanged += OnWorkspaceResized;
        Matrix.SizeChanged += (
            _,
            args
        ) => SetResourceWidth(args.NewSize.Width);
        m_snapshot = ReadLatestCapture();
        Present();
    }

    private async void OnCapture(
        object? sender,
        RoutedEventArgs args
    ) {
        CaptureButton.IsEnabled = false;
        Status.Text = "Waiting for the next compiled frame…";
        try
        {
            EditorActionResult result = m_actions.Execute(new EditorActionRequest(RenderGraphActionIDs.CAPTURE));
            if (result.completion is { } completion)
            {
                result = await completion;
            }
            if (!result.succeeded)
            {
                Status.Text = result.message;
                return;
            }

            if (ReadLatestCapture() is not { } snapshot)
            {
                Status.Text = "Frame capture unavailable";
                return;
            }
            m_snapshot = snapshot;
            Select(null);
            Present();
            if (!m_snapshot.succeeded)
            {
                OnShowDiagnostics(sender, args);
            }
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Frame capture canceled";
        }
        catch (Exception exception)
        {
            Status.Text = "Frame capture failed";
            Select(null);
            OpenDetails("Capture error", exception.Message);
        }
        finally
        {
            CaptureButton.IsEnabled = true;
        }
    }

    private RenderGraphSnapshot? ReadLatestCapture()
        => m_queries.CaptureQuery(new EditorQueryRequest(RenderGraphActionIDs.LATEST_GRAPH_QUERY)).value as RenderGraphSnapshot;

    private void OnFilterChanged(
        object? sender,
        RoutedEventArgs args
    ) => Present();

    private void OnClearFilters(
        object? sender,
        RoutedEventArgs args
    ) {
        Search.Clear();
        PassFilter.SelectedIndex = 0;
        ResourceFilter.SelectedIndex = 0;
        ShowCulled.IsChecked = false;
    }

    private void OnCloseDetails(
        object? sender,
        RoutedEventArgs args
    ) => Select(null);

    private void OnShowDiagnostics(
        object? sender,
        RoutedEventArgs args
    ) {
        if (m_snapshot is not { } snapshot)
        {
            return;
        }
        Select(null);
        OpenDetails("Frame diagnostics", $"Frame {snapshot.frameIndex:N0}");
        foreach (RenderGraphDiagnostic diagnostic in snapshot.diagnostics)
        {
            AddDetail(diagnostic.severity.ToString(), $"{diagnostic.code} · {diagnostic.message}");
        }
    }

    private void OnWorkspaceResized(
        object? sender,
        SizeChangedEventArgs args
    ) {
        double width = args.NewSize.Width;
        bool side = width >= 700;
        Grid.SetColumn(DetailsPane, side ? 1 : 0);
        Grid.SetRow(DetailsPane, side ? 0 : 1);
        DetailsPane.Width = side ? 262 : double.NaN;
        DetailsPane.MaxHeight = side ? double.PositiveInfinity : 108;
        DetailsPane.BorderThickness = side ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
    }

    private void OnMatrixScrolled(
        object? sender,
        ScrollChangedEventArgs args
    ) => SyncMatrixHeaders();

    private void SyncMatrixHeaders()
    {
        if (Headers.Children.Count != 0)
        {
            Canvas.SetLeft(Headers.Children[0], -MatrixScroll.Offset.X);
            UpdatePassLabelWidths();
        }
        if (ResourceHeaders.Children.Count != 0)
        {
            Canvas.SetTop(ResourceHeaders.Children[0], -MatrixScroll.Offset.Y);
        }
    }

    private void SetResourceWidth(double available)
    {
        double width = Math.Clamp(Math.Floor(available * 0.32), 100, 240);
        Matrix.ColumnDefinitions[0].Width = new GridLength(width);
        if (ResourceHeaders.Children.FirstOrDefault() is Panel rows)
        {
            rows.Width = width;
        }
    }

    private void Present()
    {
        if (m_snapshot is not { } snapshot)
        {
            return;
        }
        Search.IsVisible = true;
        ShowCulled.IsVisible = snapshot.succeeded && snapshot.culledPassCount > 0;
        ShowDiagnostics.IsVisible = snapshot.diagnostics.Count > 0;
        ShowDiagnostics.Content = $"Diagnostics ({snapshot.diagnostics.Count})";
        int scheduled = snapshot.passes.Count - snapshot.culledPassCount;
        Status.Text = snapshot.succeeded
                      ? $"Frame {snapshot.frameIndex:N0}\n{scheduled} scheduled"
                      : $"Frame {snapshot.frameIndex:N0}\nCompilation failed";

        RenderGraphPassSnapshot[] passes = snapshot.passes.Where(pass => MatchesPass(snapshot, pass)).ToArray();
        int[] resources = Enumerable.Range(0, snapshot.resources.Count)
            .Where(index => MatchesResource(snapshot.resources[index]))
            .ToArray();
        string query = Search.Text?.Trim() ?? string.Empty;
        if (query.Length != 0)
        {
            (passes, resources) = SearchMatrix(snapshot, passes, resources, query);
        }
        bool hasMatches = passes.Length != 0 || resources.Length != 0;
        MatrixScroll.IsVisible = hasMatches;
        ClearFilters.IsVisible = !hasMatches && snapshot.passes.Count + snapshot.resources.Count != 0;
        if (!hasMatches)
        {
            EmptyTitle.Text = snapshot.passes.Count + snapshot.resources.Count == 0 ? "This frame is empty" : "No matching passes or resources";
            EmptyMessage.Text = snapshot.passes.Count + snapshot.resources.Count == 0
                                ? "The captured graph declared no passes or resources."
                                : "Adjust the pass filter, resource filter, or search.";
        }
        VisibleCounts.Text = $"{resources.Length} of {snapshot.resources.Count} resources";
        BuildMatrix(snapshot, passes, resources);
        MatrixScroll.Offset = default;
        SyncMatrixHeaders();

        if (m_selection is { } selection && (
            (selection.pass is { } pass && !passes.Contains(pass))
            || (selection.resource is int resource && !resources.Contains(resource))
        )) {
            Select(null);
        }
        else
        {
            UpdateSelection();
        }
    }

    private bool MatchesPass(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot pass
    ) {
        if (snapshot.succeeded && pass.executionIndex is null && ShowCulled.IsChecked != true)
        {
            return false;
        }
        return PassFilter.SelectedIndex switch
        {
            1 => pass.kind == RenderPassKind.Raster,
            2 => pass.kind == RenderPassKind.Compute,
            3 => pass.kind == RenderPassKind.Copy,
            _ => true
        };
    }

    private bool MatchesResource(RenderGraphResourceSnapshot resource)
        => ResourceFilter.SelectedIndex switch
    {
        1 => resource.texture is not null,
        2 => resource.buffer is not null,
        3 => resource.imported,
        4 => !resource.imported,
        _ => true
    };

    private static (RenderGraphPassSnapshot[] passes, int[] resources) SearchMatrix(
        RenderGraphSnapshot snapshot,
        RenderGraphPassSnapshot[] passes,
        int[] resources,
        string query
    ) {
        HashSet<RenderGraphPassSnapshot> namedPasses = passes
            .Where(pass => pass.name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToHashSet();
        HashSet<int> namedResources = resources
            .Where(index => snapshot.resources[index].name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToHashSet();
        HashSet<int> passResources = namedPasses.SelectMany(static pass => pass.uses)
            .Select(static use => use.resourceIndex)
            .ToHashSet();
        return (
            passes.Where(pass => namedPasses.Contains(pass) || pass.uses.Any(use => namedResources.Contains(use.resourceIndex))).ToArray(),
            resources.Where(index => namedResources.Contains(index) || passResources.Contains(index)).ToArray()
        );
    }

    private readonly record struct GraphSelection(
        RenderGraphPassSnapshot? pass,
        int? resource
    );
}
