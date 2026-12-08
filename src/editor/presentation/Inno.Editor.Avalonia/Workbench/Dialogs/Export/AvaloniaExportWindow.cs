using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Build;
using Inno.Build.Managed;
using Inno.Editor.Exporting;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaExportWindow : Window
{
    private readonly ExportWindowModule m_form;
    private readonly Action<Action> m_enqueue;
    private readonly StackPanel m_fields = new() { Spacing = 8 };
    private readonly TextBlock m_message = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar m_progress = new() { Minimum = 0, Maximum = 1, IsVisible = false };

    private readonly Button m_close = new()
    {
        Content = "Close",
        IsCancel = true
    };

    private readonly Button m_export = new() { Classes = { "accent" }, Content = "Export", IsDefault = true };
    private readonly bool m_plugin;
    private string? m_error;
    private bool m_retiring;
    private bool m_closed;

    internal AvaloniaExportWindow(
        ExportWindowModule form,
        bool plugin,
        Action<Action> enqueue
    ) {
        m_form = form;
        m_plugin = plugin;
        m_enqueue = enqueue;
        Classes.Add("editor-dialog");
        Title = plugin ? "Export as Plugin" : "Export as Game";
        Width = 690;
        Height = plugin ? 370 : 590;
        MinWidth = 410;
        MinHeight = 280;

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(m_fields);
        body.Children.Add(m_progress);
        body.Children.Add(m_message);
        var scroll = new ScrollViewer { Classes = { "dialog-body" }, Content = body };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        m_close.Click += (
            _,
            _
        ) => Close();
        m_export.Click += (
            _,
            _
        ) => Submit();
        buttons.Children.Add(m_export);
        buttons.Children.Add(m_close);
        var layout = new DockPanel();
        var footer = new Border { Classes = { "dialog-footer" }, Child = buttons };
        DockPanel.SetDock(footer, DockEdge.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(scroll);
        Content = layout;
        if (plugin)
        {
            AddPluginFields();
        }
        else
        {
            AddGameFields();
        }
        Refresh();
    }

    internal bool isSuperseded => m_plugin ? m_form.isGameVisible : m_form.isPluginVisible;

    /// <inheritdoc/>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!m_retiring && progress is { isBusy: true })
        {
            e.Cancel = true;
        }
    }

    /// <inheritdoc/>
    protected override void OnClosed(EventArgs e)
    {
        m_closed = true;
        Content = null;
        base.OnClosed(e);
    }

    internal void Refresh()
    {
        EditorExportProgress? snapshot = progress;
        bool busy = snapshot is { isBusy: true };
        m_fields.IsEnabled = !busy;
        m_close.IsEnabled = !busy;
        m_export.Content = busy ? "Cancel" : "Export";
        m_export.Classes.Set("accent", !busy);
        m_export.IsDefault = !busy;
        m_export.IsEnabled = snapshot is not { cancellationRequested: true, isBusy: true };
        m_progress.IsVisible = busy;
        m_progress.IsIndeterminate = busy && snapshot?.fraction is null;
        m_progress.Value = snapshot?.fraction ?? 0;
        string message = m_error ?? (snapshot switch
        {
            { error.Length: > 0 } failed => failed.error,
            { } current => current.status,
            _ => m_form.formError
        });
        m_message.Text = message;
        m_message.IsVisible = message.Length != 0;
    }

    internal void Retire()
    {
        m_retiring = true;
        Close();
    }

    private EditorExportProgress? progress => m_plugin ? m_form.pluginProgress : m_form.gameProgress;

    private void Submit()
    {
        long? operation = progress is { isBusy: true } active ? active.operationID : null;
        m_enqueue(() =>
        {
            if (m_closed)
            {
                return;
            }
            if (operation is { } activeOperation)
            {
                m_form.Cancel(activeOperation);
                return;
            }
            BeginExport();
        });
    }

    private void BeginExport()
    {
        if (m_form.isPluginBusy || m_form.isGameBusy)
        {
            return;
        }
        try
        {
            m_error = null;
            if (m_plugin)
            {
                m_form.BeginPluginExport();
            }
            else
            {
                m_form.BeginGameExport();
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidOperationException
                                          or NotSupportedException or UnauthorizedAccessException)
        {
            m_error = exception.Message;
        }
    }

    private void AddPluginFields()
    {
        AddField("Plugin ID", new TextBlock { Text = m_form.pluginID, TextWrapping = TextWrapping.Wrap });
        AddField("Display Name", AvaloniaFormFields.Text(m_form.pluginDisplayName, value => m_form.pluginDisplayName = value));
        AddField("Destination", AvaloniaFormFields.Text(m_form.pluginOutputPath, value => m_form.pluginOutputPath = value));
        TextBox dependencies = AvaloniaFormFields.Text(
            string.Join(", ", m_form.pluginDependencyIDs),
            value => m_form.pluginDependencyIDs = value.Split(
                ',',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
            )
        );
        dependencies.PlaceholderText = "Comma-separated installed Plugin IDs";
        AutomationProperties.SetName(dependencies, "Dependency Plugin IDs");
        AddField("Dependency Plugin IDs", dependencies);
        AddField(
            "Include Dependency Packages",
            AvaloniaFormFields.Check(m_form.includePluginDependencies, value => m_form.includePluginDependencies = value)
        );
    }

    private void AddGameFields()
    {
        AddField("Application ID", new TextBlock { Text = m_form.gameApplicationID, TextWrapping = TextWrapping.Wrap });
        AddField("Product Name", AvaloniaFormFields.Text(m_form.gameProductName, value => m_form.gameProductName = value));
        AddField(
            "Persistent Data Folder",
            AvaloniaFormFields.Text(m_form.gamePersistentDataPath, value => m_form.gamePersistentDataPath = value)
        );
        AddField("Startup Scene", AvaloniaFormFields.Text(m_form.gameStartupScene, value => m_form.gameStartupScene = value));
        AddField("Initial Width", AvaloniaFormFields.PositiveInt(m_form.gameWindowWidth, value => m_form.gameWindowWidth = value));
        AddField("Initial Height", AvaloniaFormFields.PositiveInt(m_form.gameWindowHeight, value => m_form.gameWindowHeight = value));

        var deploymentHost = new ContentControl();
        BuildTargetID[] targets = m_form.availableGameTargets.Append(m_form.gameTarget).Distinct().ToArray();
        AddField(
            "Target",
            AvaloniaFormFields.Select(targets, m_form.gameTarget, m_form.GetGameTargetDisplayName, target =>
            {
                m_form.gameTarget = target;
                deploymentHost.Content = CreateDeploymentField();
            })
        );
        deploymentHost.Content = CreateDeploymentField();
        AddField("Managed Deployment", deploymentHost);
        AddField(
            "Output Directory",
            AvaloniaFormFields.Text(m_form.gameOutputDirectory, value => m_form.gameOutputDirectory = value)
        );
    }

    private ComboBox CreateDeploymentField()
    {
        ManagedDeploymentID?[] deployments = m_form.availableManagedDeployments
            .Select(static mode => (ManagedDeploymentID?)mode)
            .Prepend(null)
            .Append(m_form.gameManagedDeployment)
            .Distinct()
            .ToArray();
        return AvaloniaFormFields.Select(
            deployments,
            m_form.gameManagedDeployment,
            static value => value?.value ?? "Platform default",
            value => m_form.gameManagedDeployment = value
        );
    }

    private void AddField(
        string label,
        Control field
    ) {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 8 };
        row.Children.Add(new TextBlock
        {
            Text = label,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        m_fields.Children.Add(row);
    }
}
